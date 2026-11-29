/**********************************************************************\

 RageLib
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
using System.IO;
using System.Linq;
using System.Text;
using RageLib.FileSystem;
using CommonFile = RageLib.FileSystem.Common.File;
using CommonDirectory = RageLib.FileSystem.Common.Directory;

namespace RageLib.GtaVI.Audio
{
  /// <summary>
  /// Recovers the names of GTA VI speech streams from the game's own files: no name list ships with SparkIV.
  /// </summary>
  /// <remarks>
  /// A stream's id is the 29-bit joaat of its name (<c>joaat(lowercase name) &amp; 0x1FFFFFFF</c>), as in GTA V:
  /// "DJ_INTRO_01" is a stream of several radio stations. Speech streams are named
  /// <c>&lt;context&gt;_&lt;variation&gt;</c> - "INCOMING_REACTION_01", "ACACFSH_AAAC_02". The contexts are
  /// written out in the game's conversation metadata (audio\conversations*.rpf: rage::par data whose
  /// naConvProjectionMetadata has Context and Subtitle strings), so every string there, with "", "_01" ...
  /// "_20" after it, is a candidate name.
  /// <para>
  /// A 29-bit hash matches some candidate by chance now and then, so a name is only taken for a stream of a
  /// container in which another stream matched a candidate of the same family (the name without its variation
  /// and its last part: "ACACFSH" for "ACACFSH_AAAC_02") and in which at least one stream in a hundred is named.
  /// Checked against the same candidates turned back to front (which cannot be names): about one wrong name in
  /// eight hundred, in containers that are not speech. Scripted story speech comes out 80-90 % named, the
  /// ambient speech of peds and players less (their contexts come from the AI's rules, which are hashed).
  /// </para>
  /// </remarks>
  public static class AwcNames
  {
    private const int Version = 1;
    private const int Variations = 21; // "", "_01" ... "_20"
    private static readonly object Lock = new object();
    private static string _gameDir;
    private static string[] _bases;
    private static ulong[] _table;    // (hash29 << 32) | (base index * 32 + variation), sorted

    /// <summary>Names what it can of <paramref name="awc"/>'s streams (sets <see cref="AwcStream.KnownName"/>),
    /// reading the conversation metadata of the game in <paramref name="gameDir"/> the first time (then from a
    /// cache). Returns how many streams got a name.</summary>
    public static int Apply(AwcFile awc, string gameDir)
    {
      if (awc == null || awc.Streams.Count == 0)
      {
        return 0;
      }
      int shipped = ApplyShipped(awc);
      if (string.IsNullOrEmpty(gameDir))
      {
        return shipped;
      }
      return shipped + ApplySpeech(awc, gameDir);
    }

    // ---- The names shipped with SparkIV (Data\GTAVI.awc_names.tsv, from data/names/gtavi/audio.tsv). ----

    private static readonly Dictionary<string, Dictionary<uint, (string name, char status)>> _shippedLists =
      new Dictionary<string, Dictionary<uint, (string name, char status)>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names RDR2 streams from the list shipped with SparkIV (Data\RDR2.awc_names.tsv, from
    /// data/names/rdr2/audio.tsv): names found by SparkIV research that the RDR2 names database lacks.</summary>
    public static int ApplyRdr2(AwcFile awc) => awc == null ? 0 : ApplyList(awc, "RDR2.awc_names.tsv");

    private static int ApplyShipped(AwcFile awc) => ApplyList(awc, "GTAVI.awc_names.tsv");

    /// <summary>
    /// Names streams from a list in SparkIV's Data folder ("hash29&lt;TAB&gt;name&lt;TAB&gt;status", status 'c'
    /// confirmed, 'l' likely, 'g' guess). Streams that already have a name keep it.
    /// </summary>
    /// <summary>The name of a GTA VI stream id from the list shipped with SparkIV, or null.</summary>
    public static string ShippedName(uint streamId, out RageLib.Common.NameConfidence confidence)
    {
      confidence = RageLib.Common.NameConfidence.Sure;
      if (!ShippedList("GTAVI.awc_names.tsv").TryGetValue(streamId, out var n)) return null;
      confidence = n.status == 'g' ? RageLib.Common.NameConfidence.Guess
                 : n.status == 'c' || n.status == 'v' ? RageLib.Common.NameConfidence.Sure
                 : RageLib.Common.NameConfidence.Likely;
      return n.name;
    }

    /// <summary>Every name of the GTA VI stream list shipped with SparkIV.</summary>
    public static IEnumerable<string> ShippedNames() => ShippedList("GTAVI.awc_names.tsv").Values.Select(v => v.name);

    private static int ApplyList(AwcFile awc, string leaf)
    {
      var map = ShippedList(leaf);
      int named = 0;
      foreach (var stream in awc.Streams)
      {
        if (stream.Id == 0 || !string.IsNullOrEmpty(stream.KnownName) || !map.TryGetValue(stream.Id, out var n)) continue;
        stream.KnownName = n.name;
        stream.NameConfidence = n.status == 'g' ? RageLib.Common.NameConfidence.Guess
                              : n.status == 'c' || n.status == 'v' ? RageLib.Common.NameConfidence.Sure
                              : RageLib.Common.NameConfidence.Likely;
        named++;
      }
      return named;
    }

    private static Dictionary<uint, (string name, char status)> ShippedList(string leaf)
    {
      Dictionary<uint, (string name, char status)> map;
      lock (Lock)
      {
        if (!_shippedLists.TryGetValue(leaf, out map))
        {
          map = new Dictionary<uint, (string, char)>();
          string file = Path.Combine(AppContext.BaseDirectory, "Data", leaf);
          try
          {
            if (System.IO.File.Exists(file))
              foreach (string line in System.IO.File.ReadLines(file))
              {
                if (line.Length == 0 || line[0] == '#') continue;
                string[] f = line.Split('\t');
                if (f.Length >= 2 && uint.TryParse(f[0], System.Globalization.NumberStyles.HexNumber, null, out uint id))
                  map[id] = (f[1], f.Length > 2 && f[2].Length == 1 ? f[2][0] : 'l');
              }
          }
          catch (IOException) { }
          _shippedLists[leaf] = map;
        }
      }
      return map;
    }

    // ApplyShipped (above): the GTA VI sound names such as GROWL_01, found by matching the RDR2 audio track names and
    // the banks' own names against the stream ids (a name is only taken when several streams of one bank share its
    // stem). These names are at best likely (29-bit hashes).

    private static int ApplySpeech(AwcFile awc, string gameDir)
    {
      string[] bases;
      ulong[] table;
      lock (Lock)
      {
        if (!string.Equals(_gameDir, gameDir, StringComparison.OrdinalIgnoreCase))
        {
          _bases = LoadBases(gameDir);
          _table = BuildTable(_bases);
          _gameDir = gameDir;
        }
        bases = _bases;
        table = _table;
      }
      if (bases.Length == 0)
      {
        return 0;
      }

      // Every candidate of every stream, then the families seen in this container.
      var candidates = new Dictionary<AwcStream, List<(int index, int variation)>>();
      foreach (var stream in awc.Streams)
      {
        if (stream.Id == 0 || !string.IsNullOrEmpty(stream.KnownName))
        {
          continue;
        }
        List<(int, int)> found = null;
        ulong key = (ulong)stream.Id << 32;
        int at = LowerBound(table, key);
        for (; at < table.Length && (table[at] >> 32) == stream.Id; at++)
        {
          uint packed = (uint)table[at];
          (found ??= new List<(int, int)>()).Add(((int)(packed / 32), (int)(packed % 32)));
        }
        if (found != null)
        {
          candidates[stream] = found;
        }
      }
      var families = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
      foreach (var found in candidates.Values)
      {
        foreach (var family in found.Select(c => Family(bases[c.index])).Distinct(StringComparer.OrdinalIgnoreCase))
        {
          families[family] = families.TryGetValue(family, out int n) ? n + 1 : 1;
        }
      }

      var names = new Dictionary<AwcStream, string>();
      foreach (var (stream, found) in candidates)
      {
        foreach (var (index, variation) in found.OrderBy(c => bases[c.index].Length + (c.variation == 0 ? 0 : 3)))
        {
          if (families[Family(bases[index])] >= 2)
          {
            names[stream] = bases[index] + Suffix(variation);
            break;
          }
        }
      }
      int streams = awc.Streams.Count(s => s.Id != 0);
      if (names.Count * 100 < streams)
      {
        return 0;
      }
      foreach (var (stream, name) in names)
      {
        stream.KnownName = name;
      }
      return names.Count;
    }

    private static string Suffix(int variation) => variation == 0 ? "" : "_" + variation.ToString("00");

    /// <summary>The family of a candidate: without its last part ("ACACFSH_AAAC" -> "ACACFSH").</summary>
    private static string Family(string name)
    {
      int cut = name.LastIndexOf('_');
      return cut > 0 ? name.Substring(0, cut) : name;
    }

    private static int LowerBound(ulong[] table, ulong key)
    {
      int lo = 0, hi = table.Length;
      while (lo < hi)
      {
        int mid = (lo + hi) >>> 1;
        if (table[mid] < key) lo = mid + 1; else hi = mid;
      }
      return lo;
    }

    private static ulong[] BuildTable(string[] bases)
    {
      var table = new ulong[bases.Length * Variations];
      int n = 0;
      for (int i = 0; i < bases.Length; i++)
      {
        for (int v = 0; v < Variations; v++)
        {
          uint hash = Joaat(bases[i] + Suffix(v)) & 0x1FFFFFFF;
          table[n++] = ((ulong)hash << 32) | (uint)(i * 32 + v);
        }
      }
      Array.Sort(table);
      return table;
    }

    /// <summary>Jenkins one-at-a-time over the lowercase name.</summary>
    public static uint Joaat(string text)
    {
      uint hash = 0;
      foreach (char c in text)
      {
        hash += (byte)char.ToLowerInvariant(c);
        hash += hash << 10;
        hash ^= hash >> 6;
      }
      hash += hash << 3;
      hash ^= hash >> 11;
      hash += hash << 15;
      return hash;
    }

    // ---- The candidates: every string of the conversation metadata, cached. ----

    private static string[] LoadBases(string gameDir)
    {
      string exe = Path.Combine(gameDir, GtaVIFileSystem.ExecutableName);
      var info = new FileInfo(exe);
      string cache = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkIV",
        $"gtavi-speech-names-v{Version}-{(info.Exists ? info.Length : 0):x}-{(info.Exists ? info.LastWriteTimeUtc.Ticks : 0):x}.txt");
      try
      {
        if (System.IO.File.Exists(cache))
        {
          return System.IO.File.ReadAllLines(cache, Encoding.ASCII).Where(l => l.Length > 0).ToArray();
        }
      }
      catch (IOException) { }

      var strings = new HashSet<string>(StringComparer.Ordinal);
      foreach (string archive in ConversationParents(gameDir))
      {
        try
        {
          Harvest(archive, strings);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException) { }
      }
      string[] bases = strings.OrderBy(s => s, StringComparer.Ordinal).ToArray();
      try
      {
        Directory.CreateDirectory(Path.GetDirectoryName(cache));
        System.IO.File.WriteAllLines(cache, bases, Encoding.ASCII);
      }
      catch (IOException) { }
      catch (UnauthorizedAccessException) { }
      return bases;
    }

    /// <summary>The archives that hold conversation metadata: data.rpf (audio\conversations.rpf) and each
    /// content pack (pack\&lt;name&gt;\&lt;name&gt;.rpf: audio\conversations_&lt;name&gt;.rpf).</summary>
    private static IEnumerable<string> ConversationParents(string gameDir)
    {
      string data = Path.Combine(gameDir, "data.rpf");
      if (System.IO.File.Exists(data))
      {
        yield return data;
      }
      string packs = Path.Combine(gameDir, "pack");
      if (Directory.Exists(packs))
      {
        foreach (string dir in Directory.EnumerateDirectories(packs))
        {
          string pack = Path.Combine(dir, Path.GetFileName(dir) + ".rpf");
          if (System.IO.File.Exists(pack))
          {
            yield return pack;
          }
        }
      }
    }

    private static void Harvest(string archive, HashSet<string> strings)
    {
      var outer = new GtaVIFileSystem();
      outer.Open(archive);
      foreach (var file in Files(outer.RootDirectory))
      {
        string name = file.Name;
        if (!name.StartsWith("conversations", StringComparison.OrdinalIgnoreCase) ||
            !name.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase))
        {
          continue;
        }
        var inner = new GtaVIFileSystem();
        string temp = null;
        if (!file.IsCompressed && file.Offset > 0 && file.CompressedSize >= 64)
        {
          inner.OpenNested(outer.ArchivePath, file.Offset, file.CompressedSize);
        }
        else
        {
          temp = Path.Combine(Path.GetTempPath(), "sparkiv-conv-" + Guid.NewGuid().ToString("N") + ".rpf");
          System.IO.File.WriteAllBytes(temp, file.GetData());
          inner.Open(temp);
        }
        try
        {
          foreach (var member in Files(inner.RootDirectory))
          {
            byte[] bytes;
            try { bytes = member.GetData(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { continue; }
            Strings(bytes, strings);
          }
        }
        finally
        {
          if (temp != null)
          {
            try { System.IO.File.Delete(temp); } catch (IOException) { }
          }
        }
      }
    }

    private static IEnumerable<CommonFile> Files(CommonDirectory directory)
    {
      foreach (var item in directory)
      {
        if (item is CommonDirectory sub)
        {
          foreach (var file in Files(sub)) yield return file;
        }
        else if (item is CommonFile file)
        {
          yield return file;
        }
      }
    }

    /// <summary>The strings of rage::par data: runs of 3 to 80 name characters between zero bytes.</summary>
    private static void Strings(byte[] data, HashSet<string> strings)
    {
      int start = -1;
      for (int i = 0; i < data.Length; i++)
      {
        byte b = data[i];
        bool letter = (b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9') || b == '_' || b == '-';
        if (letter)
        {
          if (start < 0 && i > 0 && data[i - 1] == 0) start = i;
          continue;
        }
        if (start >= 0 && b == 0 && i - start >= 3 && i - start <= 80)
        {
          strings.Add(Encoding.ASCII.GetString(data, start, i - start));
        }
        start = -1;
      }
    }
  }
}
