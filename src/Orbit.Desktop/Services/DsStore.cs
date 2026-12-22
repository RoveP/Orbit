using System.Buffers.Binary;
using System.Text;

namespace Orbit.Desktop.Services;

/// <summary>
/// Reads the "Put Back" records Finder keeps in ~/.Trash/.DS_Store: for each item it moved to the Trash, the folder it came
/// from (ptbL, relative to the volume root) and its name there (ptbN). The file is Finder's B-tree in a buddy-allocated
/// file ("Bud1"); only what's needed to walk it is read. Anything unexpected just means no records.
/// </summary>
public static class DsStore
{
    /// <summary>Trash item name → original full path, for the items Finder can put back.</summary>
    public static Dictionary<string, string> PutBackLocations(string dsStorePath, string volumeRoot = "/")
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var data = File.ReadAllBytes(dsStorePath);
            var folders = new Dictionary<string, string>(StringComparer.Ordinal);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (file, code, value) in Records(data))
            {
                if (value is not string s) continue;
                if (code == "ptbL") folders[file] = s;
                else if (code == "ptbN") names[file] = s;
            }
            foreach (var (file, folder) in folders)
            {
                var dir = folder.StartsWith('/') ? folder : Path.Combine(volumeRoot, folder);
                result[file] = Path.Combine(dir, names.GetValueOrDefault(file, file));
            }
        }
        catch { /* unreadable or not a .DS_Store: nothing known */ }
        return result;
    }

    private static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at, 4));

    /// <summary>Every record: (file name, 4-letter code, value: string for ustr, long for long/shor, else null).</summary>
    internal static List<(string File, string Code, object? Value)> Records(byte[] d)
    {
        var list = new List<(string, string, object?)>();
        // Header: 00 00 00 01 'Bud1', then the root block's offset and size. Offsets count from byte 4.
        if (d.Length < 36 || U32(d, 0) != 1 || Encoding.ASCII.GetString(d, 4, 4) != "Bud1") return list;
        var rootOffset = (int)U32(d, 8) + 4;
        var p = rootOffset;
        var count = (int)U32(d, p); p += 8; // block count, then 4 unused bytes
        if (count < 0 || count > 100_000) return list;
        var addresses = new uint[count];
        for (var i = 0; i < count; i++) addresses[i] = U32(d, p + i * 4);
        p += ((count + 255) / 256) * 256 * 4; // the address table is padded to a multiple of 256 entries
        var dirCount = (int)U32(d, p); p += 4;
        int? dsdb = null;
        for (var i = 0; i < dirCount; i++)
        {
            var len = d[p]; p += 1;
            var name = Encoding.ASCII.GetString(d, p, len); p += len;
            var block = (int)U32(d, p); p += 4;
            if (name == "DSDB") dsdb = block;
        }
        if (dsdb is not { } db || db >= count) return list;
        int BlockOffset(int id) => (int)(addresses[id] & ~0x1Fu) + 4;
        var header = BlockOffset(db);
        var root = (int)U32(d, header);
        var visited = new HashSet<int>();
        Walk(root);
        return list;

        void Walk(int node)
        {
            if (node < 0 || node >= count || !visited.Add(node)) return;
            var at = BlockOffset(node);
            var next = (int)U32(d, at);
            var n = (int)U32(d, at + 4);
            at += 8;
            for (var i = 0; i < n; i++)
            {
                if (next != 0) { Walk((int)U32(d, at)); at += 4; } // an inner node: each record follows its left child
                at = ReadRecord(at);
            }
            if (next != 0) Walk(next);
        }

        int ReadRecord(int at)
        {
            var nameLen = (int)U32(d, at); at += 4;
            var file = Encoding.BigEndianUnicode.GetString(d, at, nameLen * 2); at += nameLen * 2;
            var code = Encoding.ASCII.GetString(d, at, 4); at += 4;
            var type = Encoding.ASCII.GetString(d, at, 4); at += 4;
            object? value = null;
            switch (type)
            {
                case "long" or "shor" or "type": value = (long)U32(d, at); at += 4; break;
                case "bool": at += 1; break;
                case "comp" or "dutc": at += 8; break;
                case "blob": at += 4 + (int)U32(d, at); break;
                case "ustr":
                    var chars = (int)U32(d, at); at += 4;
                    value = Encoding.BigEndianUnicode.GetString(d, at, chars * 2); at += chars * 2;
                    break;
                default: throw new InvalidDataException("Unknown record type " + type);
            }
            list.Add((file, code, value));
            return at;
        }
    }
}
