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
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>
  /// The texts of a game's text table - GTA IV's .gxt, GTA VI's .zldbmt - by key, with search and export.
  /// One view for every game: each format comes in through <see cref="TextTable"/>.
  /// </summary>
  public sealed partial class TextTableView : UserControl
  {
    private readonly ViewerContext _context;
    private readonly TextTable _table;
    private readonly List<TextTableRow> _rows;
    private List<TextTableRow> _shown = new List<TextTableRow>();
    private string _sortKey = "";
    private bool _ascending = true;

    internal TextTableView(ViewerContext context, TextTable table)
    {
      InitializeComponent();
      _context = context;
      _table = table;
      _rows = table.Rows.ToList();

      bool several = table.Tables.Count > 1;
      TableBox.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
      if (several)
      {
        TableBox.Items.Add("All tables");
        foreach (var name in table.Tables)
        {
          TableBox.Items.Add(name);
        }
        TableBox.SelectedIndex = 0;
      }
      ShowRows();
    }

    private void ShowRows()
    {
      string filter = FilterBox.Text.Trim();
      string? table = TableBox.SelectedIndex > 0 ? TableBox.SelectedItem as string : null;
      IEnumerable<TextTableRow> rows = _rows;
      if (table != null) rows = rows.Where(r => r.Table == table);
      if (filter.Length > 0)
      {
        rows = rows.Where(r => r.Text.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                               r.KeyText.Contains(filter, StringComparison.OrdinalIgnoreCase));
      }
      _shown = rows.ToList();
      RowList.ItemsSource = _shown;
      InfoText.Text = _shown.Count.ToString("N0") + " of " + _rows.Count.ToString("N0") + " texts" +
                      (_table.Tables.Count > 1 ? " in " + _table.Tables.Count.ToString("N0") + " tables" : "") +
                      "   ·   " + _table.Format + "   ·   keys are hashes of the labels; ~x~ codes are the game's colours and buttons";
    }

    private void Filter_Changed(object sender, object e)
    {
      if (_rows != null)
      {
        ShowRows();
      }
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
      string key = (string)((Button)sender).Tag;
      _ascending = key != _sortKey || !_ascending;
      _sortKey = key;
      Func<TextTableRow, IComparable> by = key switch
      {
        "Key" => r => r.Key,
        "Table" => r => r.Table,
        "Text" => r => r.Text,
        _ => r => r.Index,
      };
      var sorted = (_ascending ? _rows.OrderBy(by) : _rows.OrderByDescending(by)).ToList();
      _rows.Clear();
      _rows.AddRange(sorted);
      ShowRows();
    }

    private void RowList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
      CopyButton.IsEnabled = RowList.SelectedItems.Count > 0;

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
      var rows = RowList.SelectedItems.OfType<TextTableRow>().OrderBy(r => _shown.IndexOf(r));
      var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
      package.SetText(string.Join(Environment.NewLine, rows.Select(r => r.KeyText + "\t" + r.Text)));
      Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }

    private async void ExportText_Click(object sender, RoutedEventArgs e)
    {
      string name = Path.GetFileNameWithoutExtension(_context.File.Name) + ".txt";
      string? path = await ViewerPages.PickSaveFileAsync(_context.Window, name, ".txt");
      if (path == null)
      {
        return;
      }
      try
      {
        var text = new StringBuilder();
        text.AppendLine("key\ttable\ttext");
        foreach (var row in _shown)
        {
          // One text per line: line breaks in a text would split it.
          text.Append(row.KeyText).Append('\t').Append(row.Table).Append('\t')
              .AppendLine(row.Text.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t"));
        }
        await System.IO.File.WriteAllTextAsync(path, text.ToString(), new UTF8Encoding(true));
        _context.ShowMessage("Exported", _shown.Count.ToString("N0") + " texts saved to " + path, false);
      }
      catch (Exception ex)
      {
        _context.ShowMessage("Could not export the texts", ex.Message, true);
      }
    }

    private async void ExportOriginal_Click(object sender, RoutedEventArgs e)
    {
      string name = _context.File.Name;
      string? path = await ViewerPages.PickSaveFileAsync(_context.Window, name, Path.GetExtension(name));
      if (path != null)
      {
        await System.IO.File.WriteAllBytesAsync(path, _context.Data);
        _context.ShowMessage("Exported", path, false);
      }
    }
  }

  /// <summary>Text tables of every game: GTA IV's .gxt, GTA VI's .zldbmt.</summary>
  internal sealed class TextTableViewer : IViewer
  {
    public object Load(RageLib.FileSystem.Common.File file, byte[] data) => TextTable.Open(file, data);

    public FrameworkElement CreateView(ViewerContext context, object loaded) => new TextTableView(context, (TextTable)loaded);
  }
}
