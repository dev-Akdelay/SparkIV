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
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using RageLib.GtaVI.Save;
using RageLib.GtaVI.Text;
using SparkIV.WinUI.Cli;

namespace SparkIV.WinUI.Services
{
  /// <summary>
  /// The story missions as the game names them, read from the user's GTA VI: the mission list
  /// (common.rpf\data\missions.meta) and the texts of one language (data.rpf\data\lang\&lt;language&gt;_final.rpf\global.zldbmt).
  /// Nothing of it is shipped with SparkIV.
  /// </summary>
  internal static class GtaVIStoryTexts
  {
    /// <summary>The languages the game has texts in: the archive's name and what to call it.</summary>
    public static readonly (string Archive, string Name)[] Languages =
    {
      ("american", "English"), ("german", "Deutsch"), ("french", "Français"), ("italian", "Italiano"), ("spanish", "Español"),
      ("mexican", "Español (México)"), ("brazilian", "Português (Brasil)"), ("polish", "Polski"), ("russian", "Русский"),
      ("japanese", "日本語"), ("korean", "한국어"), ("chinesesimp", "简体中文"), ("chinesetrad", "繁體中文"),
    };

    /// <summary>The language of SparkIV's user (its Windows display language), if the game has it; else English.</summary>
    public static string DefaultLanguage()
    {
      var culture = CultureInfo.CurrentUICulture;
      string two = culture.TwoLetterISOLanguageName;
      return two switch
      {
        "de" => "german",
        "fr" => "french",
        "it" => "italian",
        "es" => culture.Name.EndsWith("-MX", StringComparison.OrdinalIgnoreCase) ? "mexican" : "spanish",
        "pt" => "brazilian",
        "pl" => "polish",
        "ru" => "russian",
        "ja" => "japanese",
        "ko" => "korean",
        "zh" => culture.Name.Contains("Hant", StringComparison.OrdinalIgnoreCase) || culture.Name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase) ? "chinesetrad" : "chinesesimp",
        _ => "american",
      };
    }

    private static readonly Dictionary<string, GtaVIMissionCatalog> s_loaded = new Dictionary<string, GtaVIMissionCatalog>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The missions with the titles and descriptions of <paramref name="language"/>, read from the game in
    /// <paramref name="gameFolder"/> (once per game and language). Throws IOException or InvalidDataException when
    /// the game's files are not there or not read.
    /// </summary>
    public static GtaVIMissionCatalog Load(string gameFolder, string language)
    {
      string key = gameFolder + "|" + language;
      lock (s_loaded)
      {
        if (s_loaded.TryGetValue(key, out var done)) return done;
      }
      var before = Games.Current;
      try
      {
        using var session = new CliSession(null);
        string xml = Text(ReadFile(session, Path.Combine(gameFolder, "common.rpf", "data", "missions.meta")));
        var texts = new Dictionary<uint, string>();
        try
        {
          byte[] table = ReadFile(session, Path.Combine(gameFolder, "data.rpf", "data", "lang", language + "_final.rpf", "global.zldbmt"));
          foreach (var entry in ZldbFile.Open(table).Entries) texts.TryAdd(entry.Key, entry.Text);
        }
        catch (Exception ex) when (ex is CliException or IOException or InvalidDataException)
        {
          // The missions are shown by their ids then.
        }
        var catalog = GtaVIMissionCatalog.Parse(xml, k => texts.TryGetValue(k, out string? t) ? t : null);
        lock (s_loaded) s_loaded[key] = catalog;
        return catalog;
      }
      catch (CliException ex)
      {
        throw new IOException(ex.Message, ex);
      }
      finally
      {
        Games.SetCurrent(before);
      }
    }

    private static readonly Dictionary<string, GtaVIStoryGraph> s_graphs = new Dictionary<string, GtaVIStoryGraph>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The story graph of the game in <paramref name="gameFolder"/> (pack\story000: script_data.rpf\flow_core.zmt and
    /// the content records of scriptdatb_final.rpf), read once per game. Throws IOException or InvalidDataException
    /// when the files are not there or not read.
    /// </summary>
    public static GtaVIStoryGraph LoadGraph(string gameFolder)
    {
      lock (s_graphs)
      {
        if (s_graphs.TryGetValue(gameFolder, out var done)) return done;
      }
      var before = Games.Current;
      try
      {
        using var session = new CliSession(null);
        string pack = Path.Combine(gameFolder, "pack", "story000");
        byte[] flow = ReadFile(session, Path.Combine(pack, "story000.rpf", "levels", "americas", "script_data.rpf", "flow_core.zmt"));
        byte[] content = ReadFile(session, Path.Combine(pack, "story000_script.rpf", "levels", "americas", "script", "scriptdatb_final.rpf", "*.zdatb"));
        var graph = GtaVIStoryGraph.Read(flow, content);
        lock (s_graphs) s_graphs[gameFolder] = graph;
        return graph;
      }
      catch (CliException ex)
      {
        throw new IOException(ex.Message, ex);
      }
      finally
      {
        Games.SetCurrent(before);
      }
    }

    private static byte[] ReadFile(CliSession session, string path)
    {
      var found = session.Resolve(path);
      if (found.Count != 1 || found[0].File is not RageLib.FileSystem.Common.File file) throw new IOException("Not found: " + path);
      return file.GetData();
    }

    /// <summary>A metadata file's text: as stored, or zlib-compressed.</summary>
    private static string Text(byte[] data)
    {
      int start = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
      if (data.Length > start && data[start] == (byte)'<') return Encoding.UTF8.GetString(data, start, data.Length - start);
      using var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
      using var reader = new StreamReader(z, Encoding.UTF8);
      return reader.ReadToEnd();
    }
  }
}
