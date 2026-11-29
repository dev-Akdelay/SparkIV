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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using RageLib.FileSystem;
using RageLib.GtaVI.Audio;
using RageLib.GtaVI.Models;
using RageLib.GtaVI.Pc;
using Directory = RageLib.FileSystem.Common.Directory;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>
  /// GTA VI vehicle wheels. A vehicle's file has no wheels: rims and tyres are shared models in
  /// levels\americas\vehicles\vehicles_wheels.rpf (rim_*.zdr, tyre_*.zdr), each made to one size (rim diameter
  /// 1.0 and width 0.5 along x, the tyre round it). The game picks them by the vehicle's metadata
  /// (packs\base\data\vehicles\vehicle_metadata.rpf, "&lt;vehicle&gt;/vehicleinfo.zmt", which names them by joaat; its
  /// first rim and first tyre are the standard set), scales them and puts them on the wheel bones.
  /// </summary>
  internal sealed class GtaVIVehicleWheels
  {
    private static readonly object Gate = new();
    private static GtaVIVehicleWheels? s_wheels;
    private static string? s_root;

    /// <summary>joaat(model name without _hi / _mid and extension) → the best file (_hi, else the plain one, else _mid).</summary>
    private readonly Dictionary<uint, (File file, int rank, bool rim)> _models = new();
    private readonly GtaVIFileSystem? _metadata;

    private GtaVIVehicleWheels(GtaVIFileSystem? wheels, GtaVIFileSystem? metadata)
    {
      _metadata = metadata;
      if (wheels == null) return;
      foreach (var file in Files(wheels.RootDirectory))
      {
        string name = Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant();
        if (!Rpf9DrawableReader.IsDrawableExtension(Path.GetExtension(file.Name))) continue;
        bool rim = name.StartsWith("rim_", StringComparison.Ordinal);
        if (!rim && !name.StartsWith("tyre_", StringComparison.Ordinal)) continue;
        int rank = name.EndsWith("_hi", StringComparison.Ordinal) ? 0 : name.EndsWith("_mid", StringComparison.Ordinal) ? 2 : 1;
        string stem = Regex.Replace(name, "_(hi|mid)$", "");
        uint hash = AwcNames.Joaat(stem);
        if (!_models.TryGetValue(hash, out var old) || rank < old.rank) _models[hash] = (file, rank, rim);
      }
    }

    /// <summary>The wheels of the game the archives were opened from (opened once, about two seconds), or null.</summary>
    public static GtaVIVehicleWheels? ForGame()
    {
      string? exe = GtaVIFileSystem.LoadedExecutable;
      if (string.IsNullOrEmpty(exe))
      {
        string? env = Environment.GetEnvironmentVariable("RPF9_EXE");
        exe = !string.IsNullOrEmpty(env) && System.IO.File.Exists(env) ? env : null;
      }
      string? root = exe != null ? Path.GetDirectoryName(exe) : null;
      if (root == null || !System.IO.Directory.Exists(root)) return null;
      lock (Gate)
      {
        if (s_wheels != null && string.Equals(s_root, root, StringComparison.OrdinalIgnoreCase)) return s_wheels;
        var wheels = OpenNested(root, new[] { "levels.rpf", "levels_concat.rpf" }, "vehicles_wheels.rpf");
        var metadata = OpenNested(root, new[] { "packs.rpf", "packs_concat.rpf" }, "vehicle_metadata.rpf");
        s_wheels = new GtaVIVehicleWheels(wheels, metadata);
        s_root = root;
        return s_wheels;
      }
    }

    /// <summary>Whether any rim was found.</summary>
    public bool HasModels => _models.Values.Any(m => m.rim);

    /// <summary>
    /// The standard rim and tyre of <paramref name="vehicle"/> ("baller8"): the first of each that its vehicleinfo
    /// names. Null where the metadata or the model isn't found.
    /// </summary>
    public (File? rim, File? tyre) SetFor(string vehicle)
    {
      File? rim = null, tyre = null;
      var info = _metadata == null ? null : FindMetadata(_metadata.RootDirectory, vehicle);
      if (info == null) return (null, null);
      byte[] data;
      try
      {
        data = info.GetData();
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
      {
        return (null, null);
      }
      ReadOnlySpan<byte> system = data;
      if (Rpf9Resource.TryOpen(data, out _, out var sys, out _)) system = sys.Span;
      for (int o = 0; o + 4 <= system.Length && (rim == null || tyre == null); o += 4)
      {
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(system.Slice(o));
        if (!_models.TryGetValue(value, out var m)) continue;
        if (m.rim) rim ??= m.file;
        else tyre ??= m.file;
      }
      return (rim, tyre);
    }

    /// <summary>A rim or tyre by name (without extension; "_hi" is preferred), or null.</summary>
    public File? Model(string stem) => _models.TryGetValue(AwcNames.Joaat(stem.ToLowerInvariant()), out var m) ? m.file : null;

    private static File? FindMetadata(Directory root, string vehicle)
    {
      // by name ("baller8/vehicleinfo.zmt") or, where the name isn't known, by its path hash
      string wanted = (vehicle + "/vehicleinfo").ToLowerInvariant();
      string hashed = Rpf9NameDictionary.Hash(wanted).ToString("X16");
      foreach (var file in Files(root))
      {
        string stem = Path.GetFileNameWithoutExtension(file.Name);
        string ext = Path.GetExtension(file.Name).ToLowerInvariant();
        if (ext is not (".zmt" or ".pmt")) continue;
        if (stem.Equals(hashed, StringComparison.OrdinalIgnoreCase)) return file;
        if (stem.Equals("vehicleinfo", StringComparison.OrdinalIgnoreCase) &&
            file.ParentDirectory != null && file.ParentDirectory.Name.Equals(vehicle, StringComparison.OrdinalIgnoreCase)) return file;
      }
      return null;
    }

    private static GtaVIFileSystem? OpenNested(string root, string[] archives, string nested)
    {
      foreach (string archive in archives)
      {
        string path = Path.Combine(root, archive);
        if (!System.IO.File.Exists(path)) continue;
        try
        {
          var top = new GtaVIFileSystem();
          top.Open(path);
          var found = Files(top.RootDirectory).FirstOrDefault(f => f.Name.Equals(nested, StringComparison.OrdinalIgnoreCase));
          if (found == null) continue;
          var fs = new GtaVIFileSystem();
          fs.OpenNested(top.ArchivePath, found.Offset, found.CompressedSize);
          return fs;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
          // try the next archive
        }
      }
      return null;
    }

    private static IEnumerable<File> Files(Directory directory)
    {
      foreach (var item in directory)
      {
        if (item is Directory sub)
        {
          foreach (var file in Files(sub)) yield return file;
        }
        else if (item is File file)
        {
          yield return file;
        }
      }
    }
  }
}
