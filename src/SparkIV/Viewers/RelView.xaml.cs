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
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RageLib.GtaVI.Audio;

namespace SparkIV.WinUI.Viewers
{
  /// <summary>
  /// A GTA VI audio metadata chunk (.rel): the list of its objects (number, name, type, size, hash, the audio tracks
  /// it plays), the decoded fields of the selected one, the objects it refers to and the objects that refer to it
  /// (both clickable), and an overview. The text forms of the old view are still there as exports.
  /// </summary>
  public sealed partial class RelView : UserControl
  {
    private readonly ViewerContext _context;
    private readonly RelViewer.Loaded _loaded;
    private readonly RelRow[] _all;
    private readonly List<byte?> _types = new List<byte?>();
    private List<RelRow> _sorted;
    private string _sortKey = "Number";
    private bool _ascending = true;
    private Dictionary<int, List<int>>? _usedBy;
    private RelRow? _current;
    /// <summary>The sound decoder keeps caches: one caller at a time (the view and the background reference scan).</summary>
    private readonly object _decodeLock = new object();

    internal RelView(ViewerContext context, RelViewer.Loaded loaded)
    {
      InitializeComponent();
      _context = context;
      _loaded = loaded;
      var objects = loaded.Rel.Objects;
      _all = new RelRow[objects.Count];
      for (int i = 0; i < objects.Count; i++)
      {
        var obj = objects[i];
        _all[i] = new RelRow(i, obj, loaded.Names.TryGetValue(obj.NameHash, out var name) ? name : null,
                             loaded.Streams.TryGetValue(obj, out var tracks) ? tracks : null);
      }
      _sorted = _all.ToList();

      TypeBox.Items.Add("All types");
      _types.Add(null);
      foreach (var g in objects.GroupBy(o => o.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
      {
        TypeBox.Items.Add("type " + g.Key.ToString(CultureInfo.InvariantCulture) + " (" + g.Count().ToString("N0") + ")");
        _types.Add(g.Key);
      }
      TypeBox.SelectedIndex = 0;

      for (int i = 0; i < RelViewer.TextFormats.Count; i++)
      {
        var item = new MenuFlyoutItem { Text = RelViewer.TextFormats[i], Tag = i };
        item.Click += ExportText_Click;
        TextMenu.Items.Add(item);
      }

      OverviewText.Text = RelViewer.Text(loaded, 0);
      ObjectsTab.Header = "Objects (" + objects.Count.ToString("N0") + ")";
      ShowRows();
      _ = BuildUsedByAsync();
    }

    // ── list ─────────────────────────────────────────────────────────────

    private void ShowRows()
    {
      if (_all == null) return;
      string filter = FilterBox.Text.Trim();
      byte? type = TypeBox.SelectedIndex > 0 && TypeBox.SelectedIndex < _types.Count ? _types[TypeBox.SelectedIndex] : null;
      IEnumerable<RelRow> rows = _sorted;
      if (type != null) rows = rows.Where(r => r.Object.Type == type);
      if (filter.Length > 0)
      {
        if (filter.StartsWith('#') && int.TryParse(filter.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
          rows = rows.Where(r => r.Number == number);
        else
          rows = rows.Where(r => r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                 r.HashText.Contains(filter, StringComparison.OrdinalIgnoreCase));
      }
      var shown = rows.ToList();
      ObjectList.ItemsSource = shown;
      var rel = _loaded.Rel;
      int named = _all.Count(r => r.HasName);
      InfoText.Text = shown.Count.ToString("N0") + " of " + _all.Length.ToString("N0") + " objects   ·   " + _loaded.Kind +
                      ", version " + rel.Version.ToString(CultureInfo.InvariantCulture) + "   ·   " + named.ToString("N0") + " names known   ·   " +
                      _loaded.Streams.Count.ToString("N0") + " objects play named audio tracks";
    }

    private void Filter_Changed(object sender, object e) => ShowRows();

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
      string key = (string)((Button)sender).Tag;
      _ascending = key != _sortKey || !_ascending;
      _sortKey = key;
      Func<RelRow, IComparable> by = key switch
      {
        "Name" => r => r.HasName ? "0" + r.Name : "1" + r.Name,
        "Type" => r => r.Object.Type,
        "Size" => r => r.Object.Size,
        "Hash" => r => r.Object.NameHash,
        _ => r => r.Number,
      };
      _sorted = (_ascending ? _all.OrderBy(by) : _all.OrderByDescending(by)).ToList();
      ShowRows();
    }

    // ── details ──────────────────────────────────────────────────────────

    private void ObjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if (ObjectList.SelectedItem is RelRow row)
        ShowDetail(row);
    }

    private void ShowDetail(RelRow row)
    {
      _current = row;
      var obj = row.Object;
      DetailTitle.Text = row.Name;
      DetailInfo.Text = row.NumberText + "   ·   type " + obj.Type.ToString(CultureInfo.InvariantCulture) + "   ·   " +
                        obj.Size.ToString("N0") + " bytes at offset " + obj.Offset.ToString("N0") + "   ·   name hash " + row.HashText +
                        (row.Tracks.Length > 0 ? "   ·   tracks: " + row.Tracks : "");
      List<string> lines;
      lock (_decodeLock)
        lines = RelViewer.Detail(_loaded, obj);
      DetailText.Text = lines.Count > 0 ? string.Join("\n", lines) : "(no fields decoded for this type)";

      var refers = RelViewer.References(lines).Distinct().Where(n => n >= 0 && n < _all.Length && n != row.Number).Select(n => _all[n]).ToList();
      RefersList.ItemsSource = refers;
      RefersHeader.Text = "Refers to (" + refers.Count.ToString("N0") + ")";
      ShowUsedBy();
    }

    private void ShowUsedBy()
    {
      if (_current == null) return;
      if (_usedBy == null)
      {
        UsedByHeader.Text = "Used by (finding the references…)";
        UsedByList.ItemsSource = null;
        return;
      }
      var users = _usedBy.TryGetValue(_current.Number, out var list) ? list.Select(n => _all[n]).ToList() : new List<RelRow>();
      UsedByList.ItemsSource = users;
      UsedByHeader.Text = "Used by (" + users.Count.ToString("N0") + ")";
    }

    /// <summary>Which objects refer to which: decodes every object once in the background.</summary>
    private async Task BuildUsedByAsync()
    {
      Working.IsActive = true;
      try
      {
        var loaded = _loaded;
        var count = _all.Length;
        _usedBy = await Task.Run(() =>
        {
          var usedBy = new Dictionary<int, List<int>>();
          var objects = loaded.Rel.Objects;
          for (int i = 0; i < count; i++)
          {
            List<string> lines;
            lock (_decodeLock)
              lines = RelViewer.Detail(loaded, objects[i], maxBytes: 0);
            foreach (int n in RelViewer.References(lines).Distinct())
            {
              if (n < 0 || n >= count || n == i) continue;
              if (!usedBy.TryGetValue(n, out var users)) usedBy[n] = users = new List<int>();
              users.Add(i);
            }
          }
          return usedBy;
        });
        ShowUsedBy();
      }
      catch (Exception ex)
      {
        UsedByHeader.Text = "Used by (not available: " + ex.Message + ")";
      }
      finally
      {
        Working.IsActive = false;
      }
    }

    private void Link_Click(object sender, ItemClickEventArgs e)
    {
      if (e.ClickedItem is not RelRow row) return;
      if (ObjectList.ItemsSource is List<RelRow> shown && !shown.Contains(row))
      {
        TypeBox.SelectedIndex = 0;
        FilterBox.Text = "";
        ShowRows();
      }
      ObjectList.SelectedItem = row;
      ObjectList.ScrollIntoView(row);
    }

    // ── export ───────────────────────────────────────────────────────────

    private async void ExportText_Click(object sender, RoutedEventArgs e)
    {
      if (sender is not MenuFlyoutItem item || item.Tag is not int format) return;
      string name = Path.GetFileNameWithoutExtension(_context.File.Name) + " - " + RelViewer.TextFormats[format].ToLowerInvariant() + ".txt";
      string? path = await ViewerPages.PickSaveFileAsync(_context.Window, name, ".txt");
      if (path == null) return;
      Working.IsActive = true;
      try
      {
        var loaded = _loaded;
        string text;
        lock (_decodeLock)
          text = RelViewer.Text(loaded, format);
        await System.IO.File.WriteAllTextAsync(path, text);
        _context.ShowMessage("Exported", path, false);
      }
      catch (Exception ex)
      {
        _context.ShowMessage("Could not export", ex.Message, true);
      }
      finally
      {
        Working.IsActive = false;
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

  /// <summary>One object of a .rel chunk, as a list row and as a link.</summary>
  public sealed class RelRow
  {
    internal RelRow(int number, RelObject obj, string? name, IReadOnlyList<string>? tracks)
    {
      Number = number;
      Object = obj;
      HasName = name != null;
      HashText = obj.NameHash.ToString("X8", CultureInfo.InvariantCulture);
      Name = name ?? HashText;
      Tracks = tracks == null ? "" : string.Join(", ", tracks);
    }

    internal int Number { get; }
    internal RelObject Object { get; }
    internal bool HasName { get; }
    public string Name { get; }
    public string HashText { get; }
    public string Tracks { get; }
    public Visibility TracksVisibility => Tracks.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string NumberText => "#" + Number.ToString(CultureInfo.InvariantCulture);
    public string TypeText => Object.Type.ToString(CultureInfo.InvariantCulture);
    public string SizeText => Object.Size.ToString("N0") + " B";
    public string LinkText => NumberText + "   " + Name + "   (type " + TypeText + ")";
  }
}
