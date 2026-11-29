/**********************************************************************\

 RageLib
 Copyright (C) 2026  reditec

 GTA VI sound objects (audio.rpf\core.metadata.rpf\config\sounds*.dat166.rel), as far as they are decoded.

 Every sound object (all but the types listed in Headerless) starts with:
   u8 type
   u8 group mask G: one flag byte follows for each set bit (groups 0..7 in order)
   the flag bytes; each set bit (group-major, bit order) adds one field, sizes in FieldSizes. The sizes were solved
   from the type 12 objects whose stream id sits right after the header and their container hash
   (19,850 of 20,305 equations agree; the rest are chance stream-id hits). A header that sets a bit of unknown size
   is not decoded further.
 Then the type's own data. Child sounds are referred to by object number: the place of the object in data order.

   type 12 (plays one audio track): u32 container = joaat("<sfx pack>/<bank>"), u32 wave = joaat(track name),
            u16, u8 n, n x u32 object numbers.
   type 16: u16, then container + wave as in type 12; type 13: u8, container, wave; type 69 (no header): 4 bytes,
            container, wave.
   type 6: three u32 object numbers (0xFFFFFFFF = none) - 96 % of these objects.
   type 7, 24, 14: lists of child object numbers (see Decode).
 The container hash names the bank: 3,047 known bank names match one of the 4,253 containers (and none of the 573
 checked against the banks their stream ids are in disagrees); the wave field holds all 32 bits of the track name's
 joaat (the banks keep 29): 755 shipped track names match all 32 bits, 13 did not and were wrong.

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
using System.Text;

namespace RageLib.GtaVI.Audio
{
  /// <summary>Decodes sound objects of a sounds chunk (version 166) into readable lines.</summary>
  public sealed class RelSounds
  {
    /// <summary>Field sizes of the header, by (group, bit).</summary>
    private static readonly Dictionary<(int group, int bit), int> FieldSizes = new Dictionary<(int, int), int>
    {
      // from the type 12 objects (stream id right after the header)
      [(0, 0)] = 3, [(0, 1)] = 3, [(0, 2)] = 7,
      [(1, 0)] = 8, [(1, 2)] = 2, [(1, 3)] = 2, [(1, 4)] = 2, [(1, 5)] = 2, [(1, 6)] = 2,
      [(2, 0)] = 2, [(2, 2)] = 2, [(2, 3)] = 2, [(2, 4)] = 4, [(2, 5)] = 4, [(2, 6)] = 2, [(2, 7)] = 2,
      [(3, 0)] = 2, [(3, 1)] = 2, [(3, 2)] = 4, [(3, 3)] = 2, [(3, 5)] = 2,
      [(4, 1)] = 2, [(4, 2)] = 1, [(4, 6)] = 1, [(4, 7)] = 1,
      [(5, 1)] = 4, [(5, 3)] = 4,
      // from types with one dominant payload length (type 6: 12 bytes, 28: 25, 9: 31 ...), at least 90 % agreeing
      [(1, 1)] = 4, [(2, 1)] = 2, [(3, 7)] = 1,
      [(5, 2)] = 4, [(5, 4)] = 4, [(5, 6)] = 4, [(5, 7)] = 4,
      [(6, 0)] = 4, [(6, 1)] = 4, [(6, 2)] = 4, [(6, 3)] = 4, [(6, 5)] = 4,
      [(7, 6)] = 4,
    };

    /// <summary>
    /// What some header fields mean, from their values over all objects: 3.2 holds a key of the categories chunk in
    /// 22,186 of 27,028 objects; 2.0 is 0 / 45 / 90 / 270 / 315 (degrees); 1.2, the most common field, is -600..+300
    /// in steps of 100 (hundredths of a dB, as in GTA V). A "?" marks what is only likely.
    /// </summary>
    private static readonly Dictionary<(int group, int bit), string> FieldNames = new Dictionary<(int, int), string>
    {
      [(1, 0)] = "flags",
      [(1, 2)] = "volume? (0.01 dB)",
      [(2, 0)] = "pan (degrees)",
      [(2, 1)] = "pan variance? (degrees)",
      [(3, 2)] = "category",
    };

    /// <summary>Types whose objects start with u8 type + u32 flags (as in the other chunks) instead of the sound
    /// header: 49 (named set: u16 n, n x (name hash, object number, value)), 54 (stores its own name hash),
    /// 69 (bank + track), 53, 57, 64, 68 (not decoded).</summary>
    private static readonly HashSet<byte> Headerless = new HashSet<byte> { 49, 53, 54, 57, 64, 68, 69 };

    private readonly RelFile _rel;
    private readonly RelObject[] _byNumber;
    private readonly Func<uint, string> _bankName;
    private readonly Func<uint, string> _trackName;
    private readonly Func<uint, string> _categoryName;
    private readonly Func<uint, string> _nameOf;
    private readonly Dictionary<uint, int> _byKey = new Dictionary<uint, int>();

    /// <param name="bankName">Name for a container hash (joaat of "pack/bank"), or null.</param>
    /// <param name="trackName">Name for a full 32-bit track hash (joaat of the track name), or null.</param>
    /// <param name="categoryName">Name for a category key, or null (optional).</param>
    public RelSounds(RelFile rel, Func<uint, string> bankName, Func<uint, string> trackName, Func<uint, string> categoryName = null,
                     Func<uint, string> nameOf = null)
    {
      _categoryName = categoryName;
      _nameOf = nameOf;
      for (int i = 0; i < rel.Objects.Count; i++) _byKey.TryAdd(rel.Objects[i].NameHash, i);
      _rel = rel;
      _byNumber = new RelObject[rel.Objects.Count];
      for (int i = 0; i < rel.Objects.Count; i++) _byNumber[i] = rel.Objects[i];   // Objects are in data order
      _bankName = bankName;
      _trackName = trackName;
    }

    /// <summary>The container hashes of all type 12 objects (to look up only the bank names that are needed).</summary>
    public HashSet<uint> Containers()
    {
      var set = new HashSet<uint>();
      foreach (var o in _rel.Objects)
      {
        int at = TrackField(o);
        if (at >= 0) set.Add(U32(_rel.Data, at));
      }
      return set;
    }

    /// <summary>Whether this chunk is one this class knows (the sounds, version 166).</summary>
    public static bool Handles(RelFile rel, string kind) => kind == "Sounds" && rel.Version == 166;

    /// <summary>The object with this number (place in data order), or null.</summary>
    public RelObject ByNumber(uint number) => number < (uint)_byNumber.Length ? _byNumber[number] : null;

    /// <summary>
    /// What a type is, where the layout found here fits the role of the GTA V sound type with the same number
    /// (6 wrapper, 7 sequential, 12 simple, 14 randomized) or the content shows it (13, 16, 69 play a track; 49 is a
    /// sound set). Other numbers do not match GTA V (its 13 is multitrack, 16 dynamic entity), so they get no name.
    /// </summary>
    public static string TypeName(byte type) => type switch
    {
      6 => "wrapper (GTA V name; one child + refs)",
      7 => "sequential (GTA V name; child list)",
      12 => "simple sound: plays one track",
      13 => "plays one track",
      14 => "randomized (GTA V name; child list)",
      16 => "plays one track",
      49 => "sound set: named entries",
      69 => "plays one track",
      _ => null,
    };

    /// <summary>The decoded fields of an object, one per line; the bytes not decoded come last as hex.</summary>
    public List<string> Decode(RelObject obj)
    {
      var lines = new List<string>();
      if (TypeName(obj.Type) is string typeName) lines.Add("kind   " + typeName);
      var d = _rel.Data;
      int p = obj.Offset, end = obj.Offset + obj.Size;
      if (Headerless.Contains(obj.Type))
      {
        // these types start like the objects of the other chunks: u8 type, u32 flags
        int from = p + 1;
        if (p + 5 <= end)
        {
          lines.Add($"flags  {U32(d, p + 1):X8}");
          from = p + 5;
        }
        if (obj.Type == 69 && p + 13 <= end)
        {
          // bank and track at bytes 5 and 9 (all 1,165 objects hold a stream id of the game at byte 9)
          BankTrack(lines, d, p + 5);
          from = p + 13;
        }
        else if (obj.Type == 49 && p + 7 <= end && p + 7 + 12 * BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 5)) == end)
        {
          // a set of named entries: u16 n, n x (u32 name hash, u32 object number, u32 value); sizes always fit
          int n = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 5));
          lines.Add($"set of {n}:");
          for (int i = 0; i < n; i++)
          {
            int at = p + 7 + 12 * i;
            uint name = U32(d, at), num = U32(d, at + 4), value = U32(d, at + 8);
            lines.Add($"  {name:X8}{(_nameOf?.Invoke(name) is string nm ? " " + nm : "")} -> {(num == 0xFFFFFFFF ? "-" : Describe(num))}"
                      + (value == 0xFFFFFFFF ? "" : $", {value}"));
          }
          from = end;
        }
        else if (obj.Type == 54 && p + 9 <= end)
        {
          // the object's own name hash (all 2,557 objects), then data not decoded yet
          uint key = U32(d, p + 5);
          lines.Add($"name   {key:X8}" + (key == obj.NameHash ? " (its own name hash)" : "")
                    + (_nameOf?.Invoke(key) is string nm ? " " + nm : ""));
          from = p + 9;
        }
        Rest(lines, d, from, end);
        return lines;
      }
      if (p + 2 > end) return lines;

      // header
      byte groups = d[p + 1];
      int k = p + 2;
      var flags = new List<(int group, byte bits)>();
      for (int g = 0; g < 8; g++)
        if ((groups >> g & 1) != 0 && k < end) flags.Add((g, d[k++]));
      var fields = new List<string>();
      foreach (var (g, bits) in flags)
        for (int b = 0; b < 8; b++)
        {
          if ((bits >> b & 1) == 0) continue;
          if (!FieldSizes.TryGetValue((g, b), out int size) || k + size > end)
          {
            if (fields.Count > 0) lines.Add("header: " + string.Join(", ", fields));
            lines.Add($"header field {g}.{b} has a size not known yet; the rest is not decoded");
            Rest(lines, d, k, end);
            return lines;
          }
          string label = FieldNames.TryGetValue((g, b), out var fn) ? $"{g}.{b} {fn}" : $"{g}.{b}";
          string value = size == 2 ? BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(k)).ToString(CultureInfo.InvariantCulture) : Value(d, k, size);
          if (g == 3 && b == 2 && _categoryName?.Invoke(U32(d, k)) is string cat) value += " " + cat;
          fields.Add($"{label} = {value}");
          k += size;
        }
      if (fields.Count > 0) lines.Add("header: " + string.Join(", ", fields));

      // the type's data
      switch (obj.Type)
      {
        case 12 when k + 11 <= end:
          BankTrack(lines, d, k);
          lines.Add($"u16    {BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(k + 8))}");
          k = List(lines, d, k + 10, end, "refs");
          break;
        case 16 when k + 10 <= end:
          // u16, then bank and track like type 12 (7,375 of 9,093 containers are known bank names)
          lines.Add($"u16    {BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(k))}");
          BankTrack(lines, d, k + 2);
          k += 10;
          break;
        case 13 when k + 9 <= end:
          lines.Add($"u8     {d[k]}");
          BankTrack(lines, d, k + 1);
          k += 9;
          break;
        case 7 when k + 3 <= end:
          lines.Add($"u16    {BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(k))}");
          k = List(lines, d, k + 2, end, "children");
          break;
        case 24 when k + 6 <= end:
          lines.Add($"hash   {U32(d, k):X8}");
          lines.Add($"u8     {d[k + 4]}");
          k = List(lines, d, k + 5, end, "children");
          break;
        case 6 when k + 12 == end:
        {
          // three object numbers (0xFFFFFFFF = none): 96 % of these objects have exactly this payload
          var refs = new List<string>();
          for (int i = 0; i < 3; i++)
          {
            uint v = U32(d, k + 4 * i);
            refs.Add(v == 0xFFFFFFFF ? "-" : Describe(v));
          }
          lines.Add("refs   " + string.Join(", ", refs));
          k = end;
          break;
        }
        case 14 when k < end && k + 1 + 4 * d[k] == end:
          k = List(lines, d, k, end, "children");
          break;
      }
      Rest(lines, d, k, end);
      return lines;
    }

    /// <summary>u32 container (bank) and u32 wave (track) at <paramref name="k"/>.</summary>
    private void BankTrack(List<string> lines, byte[] d, int k)
    {
      uint container = U32(d, k), wave = U32(d, k + 4);
      lines.Add("bank   " + (_bankName(container) ?? "?") + $"  (container {container:X8})");
      lines.Add("track  " + (_trackName(wave) ?? "?") + $"  (wave {wave:X8}, stream id {wave & 0x1FFFFFFF:X8})");
    }

    /// <summary>Where an object keeps its bank + track pair (types 12, 13, 16, 69), or -1.</summary>
    private int TrackField(RelObject o)
    {
      int end = o.Offset + o.Size;
      if (o.Type == 69) return o.Offset + 13 <= end ? o.Offset + 5 : -1;
      int k = HeaderEnd(o);
      if (k < 0) return -1;
      int at = o.Type switch { 12 => k, 16 => k + 2, 13 => k + 1, _ => -1 };
      return at >= 0 && at + 8 <= end ? at : -1;
    }

    /// <summary>u8 n, n x u32 object numbers; returns the position after the list (or the start if it does not fit).</summary>
    private int List(List<string> lines, byte[] d, int k, int end, string label)
    {
      if (k >= end) return k;
      int n = d[k];
      if (k + 1 + 4 * n > end) return k;
      var sb = new StringBuilder();
      sb.Append(label).Append(' ').Append(n).Append(':');
      for (int i = 0; i < n; i++)
      {
        uint num = U32(d, k + 1 + 4 * i);
        sb.Append(i == 0 ? " " : ", ").Append(Describe(num));
      }
      lines.Add(sb.ToString());
      return k + 1 + 4 * n;
    }

    /// <summary>"#123 (type 12, BARK_01)" for an object number.</summary>
    public string Describe(uint number)
    {
      var o = ByNumber(number);
      if (o == null) return $"#{number} (?)";
      // a sound that plays a track: show the track
      int at = TrackField(o);
      string track = at >= 0 ? _trackName(U32(_rel.Data, at + 4)) : null;
      return $"#{number} (type {o.Type}{(track != null ? ", " + track : "")})";
    }

    /// <summary>Where the header of a sound object ends, or -1 if it cannot be read.</summary>
    private int HeaderEnd(RelObject o)
    {
      var d = _rel.Data;
      int p = o.Offset, end = o.Offset + o.Size;
      if (Headerless.Contains(o.Type) || p + 2 > end) return -1;
      byte groups = d[p + 1];
      int k = p + 2;
      var flags = new List<(int, byte)>();
      for (int g = 0; g < 8; g++)
        if ((groups >> g & 1) != 0 && k < end) flags.Add((g, d[k++]));
      foreach (var (g, bits) in flags)
        for (int b = 0; b < 8; b++)
        {
          if ((bits >> b & 1) == 0) continue;
          if (!FieldSizes.TryGetValue((g, b), out int size)) return -1;
          k += size;
        }
      return k <= end ? k : -1;
    }

    private static string Value(byte[] d, int at, int size) => size switch
    {
      1 => d[at].ToString(CultureInfo.InvariantCulture),
      2 => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at)).ToString(CultureInfo.InvariantCulture),
      4 => U32(d, at).ToString("X8", CultureInfo.InvariantCulture),
      _ => Convert.ToHexString(d, at, size).ToLowerInvariant(),
    };

    private static void Rest(List<string> lines, byte[] d, int from, int end)
    {
      if (from >= end) return;
      lines.Add("not decoded (" + (end - from) + " bytes): " + BitConverter.ToString(d, from, Math.Min(end - from, 256)).Replace('-', ' ').ToLowerInvariant()
                + (end - from > 256 ? " ..." : ""));
    }

    private static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));
  }
}
