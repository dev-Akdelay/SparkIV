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
using System.IO;
using System.Linq;
using RageLib.GtaIV.Pc.Text;
using RageLib.GtaVI.Text;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>
  /// One text of a game's text table, for the shared text table view: the hash of its key (labels are stored
  /// only as hashes), the table it is in and the text.
  /// </summary>
  public sealed class TextTableRow
  {
    internal TextTableRow(int index, uint key, string table, string text)
    {
      Index = index;
      Key = key;
      Table = table;
      Text = text;
    }

    internal int Index { get; }
    internal uint Key { get; }
    public string KeyText => Key.ToString("X8");
    public string Table { get; }
    public string Text { get; }
  }

  /// <summary>
  /// A text table of any game, as the text table view shows it: GTA IV's .gxt and GTA VI's .zldbmt.
  /// </summary>
  internal sealed class TextTable
  {
    private TextTable(string format, IReadOnlyList<TextTableRow> rows)
    {
      Format = format;
      Rows = rows;
      Tables = rows.Select(r => r.Table).Distinct().ToList();
    }

    /// <summary>What kind of table it is, for the status line.</summary>
    public string Format { get; }
    public IReadOnlyList<TextTableRow> Rows { get; }
    /// <summary>The tables the texts are in (GTA IV: MAIN and the mission tables; GTA VI: one).</summary>
    public IReadOnlyList<string> Tables { get; }

    public static TextTable Open(File file, byte[] data)
    {
      string extension = Path.GetExtension(file.Name);
      if (extension.Equals(".gxt", StringComparison.OrdinalIgnoreCase))
      {
        var gxt = new GxtFile();
        gxt.Open(new MemoryStream(data, writable: false));
        // Russian tables use their own letters in place of Latin-1.
        var charset = file.Name.Contains("russian", StringComparison.OrdinalIgnoreCase) ? GxtCharset.Russian : GxtCharset.Western;
        var rows = gxt.Entries.Select((e, i) => new TextTableRow(i, e.Hash, e.Table, GxtFile.ToUnicode(e.Text, charset))).ToList();
        return new TextTable("GTA IV text table (" + (charset == GxtCharset.Russian ? "Russian letters" : "Western letters") + ")", rows);
      }

      var zldb = ZldbFile.Open(data);
      string table = Path.GetFileNameWithoutExtension(file.Name);
      return new TextTable("GTA VI text database",
                           zldb.Entries.Select((e, i) => new TextTableRow(i, e.Key, table, e.Text)).ToList());
    }
  }
}
