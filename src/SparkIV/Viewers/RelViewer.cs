/**********************************************************************\

 SparkIV
 Copyright (C) 2026  reditec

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
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.UI.Xaml;
using RageLib.GtaVI.Audio;
using RageLib.GtaVI.Scripting;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>
  /// GTA VI audio metadata (audio.rpf\core.metadata.rpf\config\*.rel): an overview, the list of objects (name hash,
  /// name where known, type byte, offset, size, named stream ids found in it) and the objects with their bytes. The
  /// fields of the object types are not decoded yet.
  /// </summary>
  internal sealed class RelViewer : IViewer
  {
    private static readonly string[] FormatNames = { "Overview", "Objects", "Objects with fields" };

    /// <summary>"Objects with data" shows at most this many objects (the sounds have about 242,000).</summary>
    private const int MaxDataObjects = 20000;

    /// <summary>Bytes of each object shown in "Objects with data".</summary>
    private const int MaxDataBytes = 512;

    internal sealed class Loaded
    {
      public string FileName = "";
      public string Kind = "";
      public RelFile Rel = null!;
      public Dictionary<uint, string> Names = new Dictionary<uint, string>();
      public int FromNameTable;
      public Dictionary<RelObject, List<string>> Streams = new Dictionary<RelObject, List<string>>();
      public IReadOnlyList<(byte type, int at, int ids)> StreamFields = Array.Empty<(byte, int, int)>();
      /// <summary>The sound object decoder (sounds chunks only).</summary>
      public RelSounds? Sounds;
      public int BanksKnown, BanksUsed;
      /// <summary>References by name hash (chunks other than the sounds): to objects of this file or a category.</summary>
      public Dictionary<RelObject, List<(int at, string target, uint key)>> KeyRefs = new Dictionary<RelObject, List<(int, string, uint)>>();
      public Dictionary<uint, (int number, RelObject obj)> ByKey = new Dictionary<uint, (int, RelObject)>();
    }

    /// <summary>The object keys of a sibling chunk whose file name starts with <paramref name="prefix"/>, or null.</summary>
    private static HashSet<uint>? SiblingKeys(File file, string prefix)
    {
      var sibling = file.ParentDirectory?.OfType<File>().FirstOrDefault(f => f != file &&
        f.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".rel", StringComparison.OrdinalIgnoreCase));
      if (sibling == null) return null;
      try
      {
        return new HashSet<uint>(RelFile.Parse(sibling.GetData()).Objects.Select(o => o.NameHash));
      }
      catch (Exception) { return null; }
    }

    /// <summary>
    /// Bank names by container hash: joaat("pack/bank") for every sfx pack of config\packlist_rel.txt (next to the
    /// file) and every known .awc name.
    /// </summary>
    private static Dictionary<uint, string> BankNames(File file, HashSet<uint> wanted)
    {
      var banks = new Dictionary<uint, string>();
      var packlist = file.ParentDirectory?.OfType<File>()
        .FirstOrDefault(f => f.Name.Equals("packlist_rel.txt", StringComparison.OrdinalIgnoreCase));
      if (packlist == null) return banks;
      string[] packs;
      try
      {
        packs = Encoding.ASCII.GetString(packlist.GetData()).Split('\n', '\r')
          .Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0).Distinct().ToArray();
      }
      catch (Exception) { return banks; }
      var leaves = RageLib.GtaVI.Pc.Rpf9NameDictionary.PathsWithExtension(".awc")
        .Select(p => p.Substring(p.LastIndexOf('/') + 1).ToLowerInvariant()).Distinct().ToArray();
      foreach (var pack in packs)
        foreach (var leaf in leaves)
        {
          string name = pack + "/" + leaf;
          uint h = AwcNames.Joaat(name);
          if (wanted.Contains(h)) banks.TryAdd(h, name);
        }
      return banks;
    }

    /// <summary>Track names by their full 32-bit joaat (the sounds store all 32 bits, the banks only 29).</summary>
    private static Dictionary<uint, string> TrackNames()
    {
      var tracks = new Dictionary<uint, string>();
      foreach (var name in AwcNames.ShippedNames())
        tracks.TryAdd(AwcNames.Joaat(name), name);
      return tracks;
    }

    public object Load(File file, byte[] data)
    {
      var rel = RelFile.Parse(data);
      var loaded = new Loaded { FileName = file.FullName.TrimStart('/', '\\'), Kind = RelFile.Kind(file.Name), Rel = rel };

      // The name table next to the file (audioconfig.dat26.rel.nametable), then SparkIV's name lists.
      var sibling = file.ParentDirectory?.OfType<File>()
        .FirstOrDefault(f => f.Name.Equals(file.Name + ".nametable", StringComparison.OrdinalIgnoreCase));
      if (sibling != null)
      {
        try
        {
          loaded.Names = RelFile.ReadNameTable(sibling.GetData());
        }
        catch (Exception) { /* the names are optional */ }
      }
      foreach (var obj in rel.Objects)
      {
        if (loaded.Names.ContainsKey(obj.NameHash))
        {
          loaded.FromNameTable++;
          continue;
        }
        string? name = ScriptTypesVI.LookupHashString(obj.NameHash);
        if (name != null) loaded.Names[obj.NameHash] = name;
      }

      var refs = rel.FindStreamRefs();
      foreach (var (obj, list) in refs.ByObject)
        loaded.Streams[obj] = list.Select(r => r.name).Distinct().ToList();
      loaded.StreamFields = refs.Fields;

      for (int i = 0; i < rel.Objects.Count; i++)
        loaded.ByKey.TryAdd(rel.Objects[i].NameHash, (i, rel.Objects[i]));

      if (!RelSounds.Handles(rel, loaded.Kind))
      {
        var targets = new Dictionary<string, HashSet<uint>> { ["this"] = new HashSet<uint>(loaded.ByKey.Keys) };
        if (loaded.Kind != "Categories" && SiblingKeys(file, "categories") is HashSet<uint> categories)
          targets["category"] = categories;
        loaded.KeyRefs = rel.FindKeyRefs(loaded.Kind, targets);
      }

      if (RelSounds.Handles(rel, loaded.Kind))
      {
        var banks = new Dictionary<uint, string>();
        var tracks = TrackNames();
        var names = loaded.Names;
        loaded.Sounds = new RelSounds(rel, h => banks.TryGetValue(h, out var b) ? b : null, h => tracks.TryGetValue(h, out var t) ? t : null,
                                      h => ScriptTypesVI.LookupHashString(h), h => names.TryGetValue(h, out var n) ? n : ScriptTypesVI.LookupHashString(h));
        var containers = loaded.Sounds.Containers();
        foreach (var (h, name) in BankNames(file, containers)) banks[h] = name;
        loaded.BanksKnown = banks.Count;
        loaded.BanksUsed = containers.Count;
      }
      return loaded;
    }

    public FrameworkElement CreateView(ViewerContext context, object loaded) => new RelView(context, (Loaded)loaded);

    /// <summary>The names of the text forms the view exports, and the text of each.</summary>
    internal static IReadOnlyList<string> TextFormats => FormatNames;

    internal static string Text(Loaded l, int format) => format switch
    {
      0 => Overview(l),
      1 => Objects(l, withData: false),
      _ => Objects(l, withData: true),
    };

    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>The decoded fields of one object as lines (header, curve, group entries, references, then the bytes
    /// not decoded); object references are written "#number".</summary>
    internal static List<string> Detail(Loaded l, RelObject obj, int maxBytes = MaxDataBytes)
    {
      var rel = l.Rel;
      var lines = new List<string>();
      if (l.Sounds != null)
      {
        lines.AddRange(l.Sounds.Decode(obj));
        return lines;
      }
      var (headerSize, headerText) = rel.CommonHeader(l.Kind, obj);
      if (headerText != null) lines.Add(headerText);
      if (rel.DescribeCurve(l.Kind, obj) is List<string> curve)
      {
        lines.AddRange(curve);
        return lines;
      }
      if (rel.GroupEntries(l.Kind, obj) is List<(uint key, int offset)> group)
      {
        lines.Add("group of " + group.Count.ToString(CultureInfo.InvariantCulture) + ":");
        foreach (var (key, offset) in group)
        {
          var sb = new StringBuilder("  ");
          if (l.ByKey.TryGetValue(key, out var m))
            sb.Append('#').Append(m.number.ToString(CultureInfo.InvariantCulture)).Append(" (type ").Append(m.obj.Type.ToString(CultureInfo.InvariantCulture))
              .Append(m.obj.Offset == offset ? "" : ", offset differs").Append(')');
          else
            sb.Append(key.ToString("X8", CultureInfo.InvariantCulture)).Append(" @").Append(N(offset));
          if (l.Names.TryGetValue(key, out var gn)) sb.Append(' ').Append(gn);
          lines.Add(sb.ToString());
        }
        return lines;
      }
      if (l.KeyRefs.TryGetValue(obj, out var refs))
        foreach (var (at, target, key) in refs)
        {
          var sb = new StringBuilder("byte ").Append(at.ToString(CultureInfo.InvariantCulture)).Append(" -> ");
          if (target == "this" && l.ByKey.TryGetValue(key, out var t))
            sb.Append('#').Append(t.number.ToString(CultureInfo.InvariantCulture)).Append(" (type ").Append(t.obj.Type.ToString(CultureInfo.InvariantCulture))
              .Append(l.Names.TryGetValue(key, out var tn) ? ", " + tn : "").Append(')');
          else
            sb.Append(target).Append(' ').Append(key.ToString("X8", CultureInfo.InvariantCulture))
              .Append(ScriptTypesVI.LookupHashString(key) is string kn ? " " + kn : "");
          lines.Add(sb.ToString());
        }
      int n = Math.Min(obj.Size, maxBytes);
      for (int i = headerSize; i < n; i += 16)
      {
        var sb = new StringBuilder(i.ToString("X4", CultureInfo.InvariantCulture)).Append(' ');
        for (int k = i; k < Math.Min(i + 16, n); k++)
          sb.Append(' ').Append(rel.Data[obj.Offset + k].ToString("x2", CultureInfo.InvariantCulture));
        lines.Add(sb.ToString());
      }
      if (obj.Size > n) lines.Add("... " + N(obj.Size - n) + " more bytes");
      return lines;
    }

    /// <summary>The object numbers ("#number") the detail lines refer to.</summary>
    internal static IEnumerable<int> References(IEnumerable<string> lines)
    {
      foreach (var line in lines)
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(line, @"#(\d+)"))
          if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            yield return number;
    }

    private static string Overview(Loaded l)
    {
      var rel = l.Rel;
      var sb = new StringBuilder();
      sb.Append("# ").Append(l.FileName).Append('\n');
      sb.Append("# GTA VI audio metadata (").Append(l.Kind).Append("), version ").Append(rel.Version).Append('\n');
      sb.Append('\n');
      var types = rel.Objects.GroupBy(o => o.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToList();
      sb.Append("objects          ").Append(N(rel.Objects.Count)).Append(" in ").Append(N(rel.Data.Length))
        .Append(" bytes of data, ").Append(types.Count).Append(types.Count == 1 ? " type" : " types").Append('\n');
      int named = rel.Objects.Count(o => l.Names.ContainsKey(o.NameHash));
      sb.Append("names known      ").Append(N(named)).Append(" (name table: ").Append(N(l.FromNameTable))
        .Append(", SparkIV's name lists: ").Append(N(named - l.FromNameTable)).Append(")\n");
      sb.Append("audio tracks     ").Append(N(l.Streams.Count)).Append(" objects refer to ")
        .Append(N(l.Streams.Values.SelectMany(v => v).Distinct().Count())).Append(" named audio tracks\n");
      if (l.StreamFields.Count > 0)
        sb.Append("track fields     ").Append(string.Join(", ", l.StreamFields.Select(f => $"type {f.type} byte {f.at} ({N(f.ids)} tracks)")))
          .Append('\n');
      if (l.Sounds != null)
        sb.Append("decoded          sound header for all but 7 types; type 12 (bank + track), 7, 14, 24 (child sounds)\n")
          .Append("banks            ").Append(N(l.BanksUsed)).Append(" banks played by type 12 objects, ").Append(N(l.BanksKnown))
          .Append(" of them named\n");
      if (rel.TableAGroups > 0)
        sb.Append("table A          ").Append(N(rel.TableAGroups)).Append(" groups, ").Append(N(rel.TableAHashes)).Append(" hashes\n");
      if (rel.TableBLength > 4)
        sb.Append("table B          ").Append(N(rel.TableBLength)).Append(" bytes (not decoded)\n");
      sb.Append("after the index  ").Append(N(rel.UndecodedTail)).Append(" bytes of further tables (not decoded)\n");
      sb.Append('\n');
      sb.Append("# Objects per type (the first byte of each object)\n");
      sb.Append("# type     objects   size (bytes)\n");
      foreach (var g in types)
      {
        int min = g.Min(o => o.Size), max = g.Max(o => o.Size);
        sb.Append(g.Key.ToString(CultureInfo.InvariantCulture).PadLeft(6)).Append(N(g.Count()).PadLeft(12)).Append("   ")
          .Append(min == max ? N(min) : N(min) + " - " + N(max)).Append('\n');
      }
      sb.Append('\n');
      sb.Append("# The index gives each object as joaat(lower-case name) -> offset; names are not stored, only the\n");
      sb.Append("# name tables (.nametable) next to two chunks have them. The fields of each type are not decoded yet.\n");
      sb.Append("# A track field is a type and byte position at which at least three different named audio tracks\n");
      sb.Append("# (stream ids, low 29 bits) occur; tracks are only listed from such fields.\n");
      return sb.ToString();
    }

    private static string Objects(Loaded l, bool withData)
    {
      var rel = l.Rel;
      var sb = new StringBuilder(rel.Objects.Count * (withData ? 200 : 64));
      sb.Append("# ").Append(l.FileName).Append(" - ").Append(N(rel.Objects.Count)).Append(" objects (").Append(l.Kind)
        .Append(", version ").Append(rel.Version).Append(")\n");
      if (withData && rel.Objects.Count > MaxDataObjects)
        sb.Append("# showing the first ").Append(N(MaxDataObjects)).Append(" objects with their bytes; \"Objects\" lists them all\n");
      if (withData && l.Sounds != null)
        sb.Append("# fields as far as decoded (header, bank and track, child sounds as #number = object number in data order)\n");
      sb.Append("#  number      offset     size type  hash      name\n");
      int shown = 0, number = -1;
      foreach (var obj in rel.Objects)
      {
        number++;
        if (withData && shown++ >= MaxDataObjects) break;
        sb.Append(('#' + number.ToString(CultureInfo.InvariantCulture)).PadLeft(9))
          .Append(N(obj.Offset).PadLeft(12)).Append(N(obj.Size).PadLeft(9)).Append(obj.Type.ToString(CultureInfo.InvariantCulture).PadLeft(5))
          .Append("  ").Append(obj.NameHash.ToString("X8", CultureInfo.InvariantCulture)).Append("  ")
          .Append(l.Names.TryGetValue(obj.NameHash, out var name) ? name : "-");
        if (l.Streams.TryGetValue(obj, out var streams))
          sb.Append("   streams: ").Append(string.Join(", ", streams));
        sb.Append('\n');
        if (withData)
          foreach (var line in Detail(l, obj))
            sb.Append("            ").Append(line).Append('\n');
      }
      return sb.ToString();
    }
  }
}
