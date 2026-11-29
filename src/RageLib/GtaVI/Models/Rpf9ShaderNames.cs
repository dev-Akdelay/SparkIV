/**********************************************************************\

 RageLib - GTA VI shader names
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

#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace RageLib.GtaVI.Models
{
  /// <summary>
  /// Names of GTA VI shaders (a drawable's shader stores joaat(name) at +0). The list ships with SparkIV as
  /// Data\GTAVI.shaders.tsv (from data/names/gtavi/shaders.tsv): every name there is a string of the game's own
  /// shader database (shaders.rpf, sga_xbsx_final.fxdb) whose joaat matches.
  /// </summary>
  public static class Rpf9ShaderNames
  {
    private static readonly object Gate = new();
    private static Dictionary<uint, string>? s_names;

    /// <summary>The shader's name, or null if it isn't in the list.</summary>
    public static string? Find(uint hash) => Names().TryGetValue(hash, out var name) ? name : null;

    /// <summary>The shader's name, else "shader_" and the hash.</summary>
    public static string NameOf(uint hash) => Find(hash) ?? "shader_" + hash.ToString("x8", CultureInfo.InvariantCulture);

    /// <summary>A decal: laid over another surface and drawn over it by its texture's alpha (standard_decal*, *_decal).</summary>
    public static bool IsDecal(string? name) => name != null && name.Contains("decal", StringComparison.Ordinal);

    /// <summary>See-through by its texture's alpha (standard_vehicle_alpha, *_alpha*, glass; a looking glass is a mirror).</summary>
    public static bool IsAlpha(string? name) => name != null &&
      (name.Contains("alpha", StringComparison.Ordinal) ||
       (name.Contains("glass", StringComparison.Ordinal) && !name.Contains("looking_glass", StringComparison.Ordinal)));

    /// <summary>Cut out where its texture is see-through (fences, leaves, hair).</summary>
    public static bool IsCutout(string? name) => name != null &&
      (name.Contains("cutout", StringComparison.Ordinal) || name.Contains("alphatest", StringComparison.Ordinal));

    /// <summary>Glowing without light (lamps, signs, screens).</summary>
    public static bool IsEmissive(string? name) => name != null && name.Contains("emissive", StringComparison.Ordinal);

    private static Dictionary<uint, string> Names()
    {
      lock (Gate)
      {
        if (s_names != null) return s_names;
        var names = new Dictionary<uint, string>();
        string file = Path.Combine(AppContext.BaseDirectory, "Data", "GTAVI.shaders.tsv");
        try
        {
          if (File.Exists(file))
          {
            foreach (string line in File.ReadLines(file))
            {
              if (line.Length == 0 || line[0] == '#' || line.StartsWith("hash\t", StringComparison.Ordinal)) continue;
              string[] f = line.Split('\t');
              if (f.Length >= 2 && uint.TryParse(f[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hash))
                names[hash] = f[1];
            }
          }
        }
        catch (IOException) { /* no names: hashes are shown */ }
        catch (UnauthorizedAccessException) { }
        return s_names = names;
      }
    }
  }
}
