/**********************************************************************\

 RageLib
 Copyright (C) 2026  reditec

 GTA VI audio metadata (.rel): audio.rpf\core.metadata.rpf\config\<chunk>.dat<version>.rel.

 Layout (found on the 14 files of the game, all little-endian):
   u32 version          the number in the file name (sounds 166, game objects 581, speech 18 ...)
   u32 data length
   data                 the objects; each starts with a type byte. Offsets below are from the start of data.
   table A: u32 length (bytes after this field), u32 groups, groups x (u32 first, u32 count),
            then sum(count) x u32 hash. Only the sounds (592 groups) and game objects (2,040) have one.
   table B: u32 length, then length bytes (the speech chunks and sounds use it; layout not known yet).
   index:   u32 count, count x (u32 name hash, u32 offset): one entry per object, the hash is joaat of the
            object's lower-case name (checked against both name tables: 238 and 4,543 of 4,543 match).
   the rest: further tables (offset lists), not decoded yet.

 Object names are not stored; the name tables next to two chunks (<file>.nametable: zero-separated names)
 and SparkIV's name lists give some.

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

 You should have received a copy of the GNU General Public License
 along with this program.  If not, see <http://www.gnu.org/licenses/>.

\**********************************************************************/

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RageLib.GtaVI.Audio
{
  /// <summary>One object of an audio metadata chunk.</summary>
  public sealed class RelObject
  {
    public uint NameHash { get; init; }
    /// <summary>Offset from the start of the data block.</summary>
    public int Offset { get; init; }
    /// <summary>Up to the next object (or the end of the data block).</summary>
    public int Size { get; init; }
    /// <summary>The first byte of the object.</summary>
    public byte Type { get; init; }
  }

  /// <summary>The named audio tracks objects refer to, and the fields (type, position) they are in.</summary>
  public sealed class RelStreamRefs
  {
    public RelStreamRefs(Dictionary<RelObject, List<(int at, uint id, string name)>> byObject, List<(byte type, int at, int ids)> fields)
    {
      ByObject = byObject;
      Fields = fields;
    }

    public IReadOnlyDictionary<RelObject, List<(int at, uint id, string name)>> ByObject { get; }
    /// <summary>Reference fields: object type, byte position, number of different named stream ids there.</summary>
    public IReadOnlyList<(byte type, int at, int ids)> Fields { get; }
  }

  /// <summary>A GTA VI audio metadata chunk (.rel).</summary>
  public sealed class RelFile
  {
    public uint Version { get; private set; }
    public byte[] Data { get; private set; }
    /// <summary>The objects in data order.</summary>
    public IReadOnlyList<RelObject> Objects { get; private set; }
    public int TableAGroups { get; private set; }
    public int TableAHashes { get; private set; }
    public int TableBLength { get; private set; }
    /// <summary>Bytes after the index that are not decoded yet.</summary>
    public int UndecodedTail { get; private set; }

    /// <summary>Reads a .rel file, or throws <see cref="InvalidOperationException"/> if it does not fit the layout.</summary>
    public static RelFile Parse(byte[] file)
    {
      if (file == null || file.Length < 24) throw new InvalidOperationException("too short for audio metadata");
      uint version = U32(file, 0);
      long dataLength = U32(file, 4);
      if (8 + dataLength + 12 > file.Length) throw new InvalidOperationException("the data length runs past the end of the file");
      int p = 8 + (int)dataLength;

      int tableALength = Checked(file, p, "table A");
      int groups = tableALength >= 4 ? (int)U32(file, p + 4) : 0;
      long hashes = 0;
      for (int i = 0; i < groups && p + 8 + 8 * i + 8 <= file.Length; i++) hashes += U32(file, p + 12 + 8 * i);
      p += 4 + tableALength;
      int tableBLength = Checked(file, p, "table B");
      p += 4 + tableBLength;

      long count = U32(file, p);
      if (p + 4 + count * 8 > file.Length) throw new InvalidOperationException("the object index runs past the end of the file");
      var entries = new List<(uint hash, int offset)>((int)count);
      for (int i = 0; i < count; i++)
      {
        uint offset = U32(file, p + 8 + 8 * i);
        if (offset >= dataLength) throw new InvalidOperationException($"object {i} lies outside the data block");
        entries.Add((U32(file, p + 4 + 8 * i), (int)offset));
      }
      p += 4 + (int)count * 8;

      var data = file.AsSpan(8, (int)dataLength).ToArray();
      var starts = entries.Select(e => e.offset).Distinct().OrderBy(o => o).ToArray();
      var objects = entries.OrderBy(e => e.offset).ThenBy(e => e.hash).Select(e =>
      {
        int k = Array.BinarySearch(starts, e.offset);
        int end = k + 1 < starts.Length ? starts[k + 1] : data.Length;
        return new RelObject { NameHash = e.hash, Offset = e.offset, Size = end - e.offset, Type = data[e.offset] };
      }).ToList();

      return new RelFile
      {
        Version = version, Data = data, Objects = objects,
        TableAGroups = groups, TableAHashes = (int)hashes, TableBLength = tableBLength,
        UndecodedTail = file.Length - p,
      };
    }

    /// <summary>The kind of chunk, by the start of its file name, in the words of the game's config/chunklist.txt.</summary>
    public static string Kind(string fileName)
    {
      string n = fileName.ToLowerInvariant();
      if (n.StartsWith("sounds")) return "Sounds";
      if (n.StartsWith("game")) return "GameObjects";
      if (n.StartsWith("speech")) return "Speech";
      if (n.StartsWith("music")) return "Music";
      if (n.StartsWith("curves")) return "Curves";
      if (n.StartsWith("categories")) return "Categories";
      if (n.StartsWith("dynamix")) return "DynamicMixer";
      if (n.StartsWith("optamp")) return "ModularSynth";
      if (n.StartsWith("audioconfig")) return "AudioConfig";
      return "unknown";
    }

    /// <summary>
    /// The common start of an object in the chunks other than sounds and speech: game objects and audio config have
    /// u8 type, u24 name offset (the byte offset of the object's name in the .nametable next to the file; checked on
    /// all 238 and 4,543 objects), u32 flags (two bits per flag, 0xAA... = all unset); music, curves, categories,
    /// dynamic mixer and modular synth have u8 type, u32 flags. Returns the header length (0 if the kind has none)
    /// and a description.
    /// </summary>
    public (int size, string text) CommonHeader(string kind, RelObject obj)
    {
      int p = obj.Offset;
      switch (kind)
      {
        case "GameObjects" when obj.Type == 255:
        case "AudioConfig" when obj.Type == 255:
          return (4, "group (no flags)");
        case "GameObjects":
        case "AudioConfig":
          if (obj.Size < 8) return (0, null);
          int nameOffset = Data[p + 1] | Data[p + 2] << 8 | Data[p + 3] << 16;
          return (8, $"name offset {nameOffset}, flags {U32(Data, p + 4):X8}");
        case "Music" when obj.Type == 255:
        case "Curves" when obj.Type == 255:
        case "Categories" when obj.Type == 255:
        case "DynamicMixer" when obj.Type == 255:
        case "ModularSynth" when obj.Type == 255:
          return (1, "group (no flags)");
        case "Music":
        case "Curves":
        case "Categories":
        case "DynamicMixer":
        case "ModularSynth":
          if (obj.Size < 5) return (0, null);
          return (5, $"flags {U32(Data, p + 1):X8}");
        default:
          return (0, null);
      }
    }

    /// <summary>
    /// The fields of a curve (Curves chunk): u8 type, u32 flags, 3 bytes padding, f32 min input, f32 max input, then
    /// the type's data. Type 17 (5,008 of 5,009 objects fit): u32 n, n x (f32 x, f32 y), u32 n-1, (n-1) x (f32, f32)
    /// per segment (meaning unknown; the second looks like a shape value, -1..1). Type 4: u32 n, n x (f32 x, f32 y). Type 6: u32 n, n x f32. Type 1: f32. The type names follow GTA V's
    /// curve numbering, whose layouts these match (1 constant, 2 linear, 3 linear dB, 4 piecewise linear, 6 value table);
    /// a "?" marks a name taken from GTA V by number only. Returns null for other kinds.
    /// </summary>
    public List<string> DescribeCurve(string kind, RelObject obj)
    {
      if (kind != "Curves" || obj.Type == 255 || obj.Size < 16) return null;
      var lines = new List<string>();
      int p = obj.Offset, end = p + obj.Size;
      float F(int at) => BitConverter.ToSingle(Data, at);
      string kindName = obj.Type switch
      {
        1 => "constant", 2 => "linear", 3 => "linear dB", 4 => "piecewise linear", 5 => "equal power?", 6 => "value table",
        7 => "exponential?", 8 => "decaying exponential?", 10 => "sine?", 13 => "default distance attenuation?",
        15 => "curve set?", 17 => "piecewise with segment values", _ => "type " + obj.Type,
      };
      lines.Add($"{kindName}, input {F(p + 8).ToString("G6", CultureInfo.InvariantCulture)} .. {F(p + 12).ToString("G6", CultureInfo.InvariantCulture)}");
      int k = p + 16;
      if ((obj.Type == 17 || obj.Type == 4) && k + 4 <= end)
      {
        long n = U32(Data, k);
        if (k + 4 + 8 * n <= end)
        {
          var pts = new StringBuilder("points ");
          for (int i = 0; i < n; i++)
            pts.Append(i == 0 ? "" : ", ").Append('(').Append(F(k + 4 + 8 * i).ToString("G5", CultureInfo.InvariantCulture)).Append(" | ")
               .Append(F(k + 8 + 8 * i).ToString("G5", CultureInfo.InvariantCulture)).Append(')');
          lines.Add(pts.ToString());
          k += 4 + 8 * (int)n;
          if (obj.Type == 17 && k + 4 <= end && U32(Data, k) + 1 == n && k + 4 + 8 * (n - 1) <= end)
          {
            var seg = new StringBuilder("segments ");
            for (int i = 0; i < n - 1; i++)
              seg.Append(i == 0 ? "" : ", ").Append('(').Append(F(k + 4 + 8 * i).ToString("G5", CultureInfo.InvariantCulture)).Append(" | ")
                 .Append(F(k + 8 + 8 * i).ToString("G5", CultureInfo.InvariantCulture)).Append(')');
            lines.Add(seg.ToString());
            k += 4 + 8 * (int)(n - 1);
          }
        }
      }
      else if (obj.Type == 6 && k + 4 <= end && k + 4 + 4 * U32(Data, k) <= end)
      {
        long n = U32(Data, k);
        var vals = new StringBuilder("values ");
        for (int i = 0; i < n; i++) vals.Append(i == 0 ? "" : ", ").Append(F(k + 4 + 4 * i).ToString("G5", CultureInfo.InvariantCulture));
        lines.Add(vals.ToString());
        k += 4 + 4 * (int)n;
      }
      if (k < end)
      {
        var rest = new StringBuilder("then ");
        for (int i = k; i + 4 <= end; i += 4)
        {
          uint v = U32(Data, i);
          rest.Append(i == k ? "" : ", ").Append(v < 100000 ? v.ToString(CultureInfo.InvariantCulture) : F(i).ToString("G5", CultureInfo.InvariantCulture));
        }
        lines.Add(rest.ToString());
      }
      return lines;
    }

    /// <summary>
    /// Type 255 objects (game objects, music, dynamic mixer, ...): a group of objects of the same file. After the
    /// type byte (and the u24 name offset in game objects and audio config): u32 n, n x (u32 key, u32 offset), keys
    /// ascending; each key is the referenced object's name hash and the offset its place in the data block. Ends with
    /// 8 bytes (usually 00000000 01000000). Returns null if the object does not have this shape.
    /// </summary>
    public List<(uint key, int offset)> GroupEntries(string kind, RelObject obj)
    {
      if (obj.Type != 255) return null;
      int start = kind is "GameObjects" or "AudioConfig" ? 4 : 1;
      if (obj.Size < start + 4) return null;
      long n = U32(Data, obj.Offset + start);
      if (start + 4 + n * 8 > obj.Size) return null;
      var list = new List<(uint, int)>((int)n);
      for (int i = 0; i < n; i++)
      {
        int at = obj.Offset + start + 4 + 8 * i;
        uint offset = U32(Data, at + 4);
        if (offset >= Data.Length) return null;
        list.Add((U32(Data, at), (int)offset));
      }
      return list;
    }

    /// <summary>
    /// References from objects to objects by name hash, in 4-byte steps after the common header: each target set
    /// (label -> keys) is a chunk, e.g. this file's own keys and those of the categories chunk. Keys below 2^20
    /// are left out (the speech chunks have keys such as 0x100 that ordinary small numbers would match). A field
    /// (type, byte position) counts only if at least three different keys occur in it; in the game objects the first
    /// field (byte 8) of types 42, 18, 17, 250, 230 and 251 points to another game object in almost every object.
    /// </summary>
    public Dictionary<RelObject, List<(int at, string target, uint key)>> FindKeyRefs(string kind, IReadOnlyDictionary<string, HashSet<uint>> targets)
    {
      var hits = new List<(RelObject obj, int at, string target, uint key)>();
      foreach (var obj in Objects)
      {
        var (start, _) = CommonHeader(kind, obj);
        for (int i = Math.Max(start, 1); i + 4 <= obj.Size; i += 4)
        {
          uint v = U32(Data, obj.Offset + i);
          if (v < 1u << 20) continue;
          foreach (var (label, keys) in targets)
            if (keys.Contains(v)) { hits.Add((obj, i, label, v)); break; }
        }
      }
      var fields = new HashSet<(byte, int, string)>(hits.GroupBy(h => (h.obj.Type, h.at, h.target))
        .Where(g => g.Select(h => h.key).Distinct().Count() >= 3).Select(g => g.Key));
      var result = new Dictionary<RelObject, List<(int, string, uint)>>();
      foreach (var h in hits)
      {
        if (!fields.Contains((h.obj.Type, h.at, h.target))) continue;
        if (!result.TryGetValue(h.obj, out var list)) result[h.obj] = list = new List<(int, string, uint)>();
        list.Add((h.at, h.target, h.key));
      }
      return result;
    }

    /// <summary>The names of a name table (.nametable: each name ends with a zero byte), by joaat.</summary>
    public static Dictionary<uint, string> ReadNameTable(byte[] data)
    {
      var names = new Dictionary<uint, string>();
      int start = 0;
      for (int i = 0; i <= data.Length; i++)
      {
        if (i < data.Length && data[i] != 0) continue;
        if (i > start)
        {
          string name = Encoding.Latin1.GetString(data, start, i - start);
          names.TryAdd(AwcNames.Joaat(name), name);
        }
        start = i + 1;
      }
      return names;
    }

    /// <summary>
    /// The audio tracks the objects refer to, as far as SparkIV knows their names. A stream id (low 29 bits of a
    /// u32 at any byte position) is only taken in a reference field: a type and position at which at least three
    /// different named stream ids occur. Single hits elsewhere are mostly chance (about 7 in a million positions
    /// match some name) or a constant that happens to equal an id. In the sounds, type 12 holds its stream id
    /// at byte 6 (16,213 of 41,278 objects hit an id of the game, 66 in a random control), type 16 at byte 8.
    /// </summary>
    public RelStreamRefs FindStreamRefs()
    {
      var hits = new List<(RelObject obj, int at, uint id, string name)>();
      foreach (var obj in Objects)
      {
        int end = obj.Offset + obj.Size - 4;
        for (int i = obj.Offset; i <= end; i++)
        {
          uint id = BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(i)) & 0x1FFFFFFF;
          string name = id == 0 ? null : AwcNames.ShippedName(id, out _);
          if (name != null) hits.Add((obj, i - obj.Offset, id, name));
        }
      }
      var fields = hits.GroupBy(h => (h.obj.Type, h.at))
        .Select(g => (type: g.Key.Type, at: g.Key.at, ids: g.Select(h => h.id).Distinct().Count()))
        .Where(f => f.ids >= 3).OrderBy(f => f.type).ThenBy(f => f.at).ToList();
      var isField = new HashSet<(byte, int)>(fields.Select(f => (f.type, f.at)));
      var byObject = new Dictionary<RelObject, List<(int at, uint id, string name)>>();
      foreach (var h in hits.Where(h => isField.Contains((h.obj.Type, h.at))))
      {
        if (!byObject.TryGetValue(h.obj, out var list)) byObject[h.obj] = list = new List<(int, uint, string)>();
        list.Add((h.at, h.id, h.name));
      }
      return new RelStreamRefs(byObject, fields);
    }

    private static int Checked(byte[] file, int p, string what)
    {
      if (p + 4 > file.Length) throw new InvalidOperationException(what + " runs past the end of the file");
      long length = U32(file, p);
      if (p + 4 + length > file.Length) throw new InvalidOperationException(what + " runs past the end of the file");
      return (int)length;
    }

    private static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
  }
}
