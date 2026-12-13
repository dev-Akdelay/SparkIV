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
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RageLib.GtaVI.Save;
using RageLib.GtaVI.Scripting;
using SparkIV.WinUI.Services;
using Windows.Storage.Pickers;

namespace SparkIV.WinUI
{
  /// <summary>
  /// GTA VI save games: the containers of a saves folder (each version a folder of blobs with a manifest), what a
  /// save holds (its JSON blocks, keys named where the name lists know them) and editing values. A change is written
  /// as the container's next version, with all of the save's hashes and its authentication code made again; the
  /// version before is copied into the backup folder first.
  /// </summary>
  public sealed partial class SaveEditorWindow : Window
  {
    private static SaveEditorWindow? s_open;

    private string? _folder;
    private SaveSlot? _slot;
    private SaveGame? _save;
    private SaveExecutable? _exe;
    private SaveCipher? _cipher;
    private string? _exePath;
    private SaveTreeItem? _selected;
    private bool _changed;

    /// <summary>Opens the window (one at a time).</summary>
    public static void Open()
    {
      if (s_open != null)
      {
        s_open.Activate();
        return;
      }
      s_open = new SaveEditorWindow();
      s_open.Closed += (sender, args) => s_open = null;
      s_open.Activate();
    }

    private SaveEditorWindow()
    {
      InitializeComponent();
      QuickClose.Attach(this);
      Title = "GTA VI saves - SparkIV";
      ExtendsContentIntoTitleBar = true;
      SetTitleBar(AppTitleBar);
      Root.Loaded += (sender, args) => TitleBarColors.Apply(this, Root);
      Root.ActualThemeChanged += (sender, args) => TitleBarColors.Apply(this, Root);
      string icon = Path.Combine(AppContext.BaseDirectory, "SparkIV.ico");
      if (System.IO.File.Exists(icon))
      {
        AppWindow.SetIcon(icon);
      }
      AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));

      _folder = DefaultFolder();
      FillLanguages();
      Root.Loaded += async (sender, args) => await LoadFolderAsync();
    }

    /// <summary>The saves folder of the Xbox build when it is run on this PC, if there is one.</summary>
    private static string? DefaultFolder()
    {
      string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
      try
      {
        foreach (string dir in Directory.EnumerateDirectories(local))
        {
          string saves = Path.Combine(dir, "data", "7952987A", "saves");
          if (Directory.Exists(saves)) return saves;
        }
      }
      catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
      return null;
    }

    private void ShowInfo(InfoBarSeverity severity, string title, string message)
    {
      Info.Severity = severity;
      Info.Title = title;
      Info.Message = message;
      Info.IsOpen = true;
    }

    #region Folder and containers

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
      var picker = new FolderPicker();
      picker.FileTypeFilter.Add("*");
      WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
      var folder = await picker.PickSingleFolderAsync();
      if (folder == null) return;
      _folder = folder.Path;
      await LoadFolderAsync();
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadFolderAsync();

    private async Task LoadFolderAsync()
    {
      if (_changed && !await ConfirmDiscardAsync()) return;
      SlotList.ItemsSource = null;
      ClearSave();
      FolderText.Text = _folder ?? "(none - choose the folder the saves are in)";
      if (_folder == null || !Directory.Exists(_folder))
      {
        ShowInfo(InfoBarSeverity.Informational, "No saves folder", "Choose the folder the game's saves are in.");
        return;
      }
      List<SaveSlot> slots = await Task.Run(() => SaveSlot.FindAll(_folder));
      await LoadCatalogAsync(GameFolder());
      foreach (var s in slots) s.NameAfter(_catalog);
      SlotList.ItemsSource = slots;
      if (slots.Count == 0)
      {
        ShowInfo(InfoBarSeverity.Informational, "No saves found", "There is no save container (a version folder with a manifest) in " + _folder + ".");
        return;
      }
      Info.IsOpen = false;
      SlotList.SelectedIndex = 0;
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
      var dialog = new ContentDialog
      {
        XamlRoot = Root.XamlRoot,
        Title = "Discard the changes?",
        Content = "The changed values of " + (_slot?.Title ?? "this save") + " are not saved yet.",
        PrimaryButtonText = "Discard",
        CloseButtonText = "Cancel",
        DefaultButton = ContentDialogButton.Close,
      };
      return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private bool _restoringSelection;

    private async void SlotList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if (_restoringSelection) return;
      if (SlotList.SelectedItem is not SaveSlot slot || ReferenceEquals(slot, _slot)) return;
      if (_changed && !await ConfirmDiscardAsync())
      {
        _restoringSelection = true;
        SlotList.SelectedItem = _slot;
        _restoringSelection = false;
        return;
      }
      await OpenSlotAsync(slot);
    }

    private void ClearSave()
    {
      _slot = null;
      _save = null;
      _selected = null;
      _changed = false;
      SaveButton.IsEnabled = false;
      OverviewPanel.Children.Clear();
      BlockTree.RootNodes.Clear();
      FlagList.ItemsSource = null;
      FlagsInfo.Text = "";
      _flags = null;
      MissionPanel.Children.Clear();
      StoryHeadline.Text = "";
      StoryFacts.Text = "";
      StoryHelp.Text = "";
      _stateOf = null;
      PlayList.ItemsSource = null;
      PlayIntro.Text = "Choose a save on the left first.";
      PlayButton.IsEnabled = false;
      ShowDetail(null);
    }

    /// <summary>The GTA VI executable set in Settings (Xbox Series build), or asked for once.</summary>
    private async Task<bool> EnsureExecutableAsync()
    {
      if (_cipher != null) return true;
      string? folder = Games.InstallFolder(Games.GtaVI, Games.XboxSeries);
      string? path = folder == null ? null : Path.Combine(folder, RageLib.FileSystem.GtaVIFileSystem.ExecutableName);
      if (path == null || !System.IO.File.Exists(path))
      {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        ShowInfo(InfoBarSeverity.Informational, "The game is needed", "A slot save is read with tables from GTA VI's executable (game_scarlett_master.exe). Choose it, or set the game's folder in Settings.");
        var file = await picker.PickSingleFileAsync();
        if (file == null) return false;
        path = file.Path;
      }
      try
      {
        string chosen = path;
        (_exe, _cipher) = await Task.Run(() =>
        {
          var exe = SaveExecutable.Open(System.IO.File.ReadAllBytes(chosen));
          return (exe, SaveCipher.Find(exe));
        });
        _exePath = path;
        Info.IsOpen = false;
        return true;
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
      {
        ShowInfo(InfoBarSeverity.Error, "The executable does not open saves", ex.Message);
        return false;
      }
    }

    private async Task OpenSlotAsync(SaveSlot slot)
    {
      ClearSave();
      _slot = slot;
      try
      {
        var (header, data) = await Task.Run(() => slot.ReadBlobs());
        bool sealedSave = data.Length >= 0x10 && (BitConverter.ToInt32(data, 0xC) & 2) != 0;
        if (sealedSave && !await EnsureExecutableAsync())
        {
          _save = SaveGame.Read(header, data, null);
          ShowOverview();
          ShowStory();
          return;
        }
        _save = await Task.Run(() => SaveGame.Read(header, data, _cipher));
        if (_catalog == null)
        {
          await LoadCatalogAsync(GameFolder());
          if (SlotList.ItemsSource is List<SaveSlot> all) foreach (var s in all) s.NameAfter(_catalog);
        }
        ShowStory();
        ShowOverview();
        ShowFlags();
        ShowBlocks();
        if (_save.Type == 1 && _graph == null && await LoadGraphAsync()) ShowStory();
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
      {
        ShowInfo(InfoBarSeverity.Error, "Could not read " + slot.Title, ex.Message);
      }
    }

    #endregion

    #region Overview

    private TextBlock Line(string text, bool strong = false, bool secondary = false)
    {
      var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
      if (strong) t.Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"];
      if (secondary) t.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
      return t;
    }

    private void ShowOverview()
    {
      OverviewPanel.Children.Clear();
      if (_save == null || _slot == null) return;
      OverviewPanel.Children.Add(Line(_save.Title.Length > 0 ? _save.Title : _slot.Name, strong: true));
      OverviewPanel.Children.Add(Line(_slot.Name + "  ·  version " + _slot.Version + "  ·  " + _slot.Written.ToString("g", CultureInfo.CurrentCulture), secondary: true));
      string kind = _save.Type switch { 1 => "slot save (story progress)", 2 => "profile settings", 3 => "player profile", _ => "type " + _save.Type };
      var facts = new StringBuilder();
      facts.AppendLine("Kind: " + kind + (_save.IsEncrypted ? ", compressed and encrypted" : _save.IsSealed ? ", compressed (older build, not encrypted)" : ""));
      facts.AppendLine("Size: " + _save.Data.Length.ToString("N0", CultureInfo.CurrentCulture) + " bytes stored, " +
                       _save.Body.Length.ToString("N0", CultureInfo.CurrentCulture) + " bytes of content");
      if (_save.Type == 1)
      {
        string mission = _catalog?.ByIndex(_save.MissionIndex) is GtaVIMission m ? m.Title + " (" + m.Id + ")" : "mission " + _save.MissionIndex;
        facts.AppendLine("Load menu: " + mission + ", " + Math.Floor(_save.Percent).ToString("0", CultureInfo.CurrentCulture) + " % complete, " + _save.StoryMissionsPassed + " story missions passed (the header's mission number " +
                         _save.MissionIndex + " and completion)");
      }
      var problems = _save.CheckHashes();
      facts.Append("Hashes: " + (problems.Count == 0 ? "all as the game checks them" : "not matching: " + string.Join(", ", problems)));
      OverviewPanel.Children.Add(Line(facts.ToString()));
      if (_save.IsSealed && _save.Body.Length == 0)
      {
        OverviewPanel.Children.Add(Line("The content is encrypted; it is read with GTA VI's executable (Settings, or choose it when asked).", secondary: true));
        return;
      }
      if (_save.Document is not JsavDocument doc)
      {
        OverviewPanel.Children.Add(Line("This container holds no story blocks (only slot saves do).", secondary: true));
        return;
      }
      int code = doc.Blocks.Count(b => !b.IsScript);
      OverviewPanel.Children.Add(Line(code + " blocks of the game's code and " + (doc.Blocks.Count - code) + " of its scripts; the Blocks tab shows and edits all of them."));

      // story progress as far as it is read
      OverviewPanel.Children.Add(Line("Story", strong: true));
      var story = SaveStory.Read(doc);
      OverviewPanel.Children.Add(Line(story.Clock ?? "Clock: not found", secondary: story.Clock == null));
      if (SaveFlags.Find(doc) is SaveFlowFlags flags)
      {
        var set = flags.Set;
        var named = set.Select(h => SaveNames.Find(h)).Where(n => n != null).ToList();
        OverviewPanel.Children.Add(Line("Story flags set: " + set.Count + (named.Count > 0 ? " (" + string.Join(", ", named) + (named.Count < set.Count ? ", " + (set.Count - named.Count) + " not named" : "") + ")" : "") +
                                        ". The Story flags tab sets and clears them."));
      }
      if (story.Missions.Count > 0)
      {
        OverviewPanel.Children.Add(Line("Missions recorded in the save (" + story.Missions.Count + "):"));
        foreach (string m in story.Missions) OverviewPanel.Children.Add(Line("   " + m));
      }
      OverviewPanel.Children.Add(Line(
        "Which values make up the story progress (the current mission, what is unlocked) is not fully known yet: most keys are " +
        "hashes of names that are not in the name lists. Values can be changed in the Blocks tab; the game accepts a save written " +
        "here, but a value it does not expect may break the story. Keep the backup.", secondary: true));
    }

    #endregion

    #region Story

    private GtaVIMissionCatalog? _catalog;
    private string _language = GtaVIStoryTexts.DefaultLanguage();
    private bool _fillingLanguages;

    private void FillLanguages()
    {
      _fillingLanguages = true;
      LanguageBox.Items.Clear();
      foreach (var (archive, name) in GtaVIStoryTexts.Languages) LanguageBox.Items.Add(new ComboBoxItem { Content = name, Tag = archive });
      LanguageBox.SelectedIndex = Math.Max(0, Array.FindIndex(GtaVIStoryTexts.Languages, l => l.Archive == _language));
      _fillingLanguages = false;
    }

    private async void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if (_fillingLanguages || LanguageBox.SelectedItem is not ComboBoxItem { Tag: string archive } || archive == _language) return;
      _language = archive;
      _catalog = null;
      await LoadCatalogAsync(GameFolder());
      if (SlotList.ItemsSource is List<SaveSlot> slots)
      {
        var selected = SlotList.SelectedItem;
        foreach (var s in slots) s.NameAfter(_catalog);
        _restoringSelection = true;
        SlotList.ItemsSource = null;
        SlotList.ItemsSource = slots;
        SlotList.SelectedItem = selected;
        _restoringSelection = false;
      }
      ShowStory();
    }

    /// <summary>The game's folder: the executable's, or the one set in Settings.</summary>
    private string? GameFolder() =>
      _exePath != null ? Path.GetDirectoryName(_exePath) : Games.InstallFolder(Games.GtaVI, Games.XboxSeries);

    /// <summary>Reads the missions and their texts from the game (once per language); quietly nothing when it is not there.</summary>
    private async Task LoadCatalogAsync(string? gameFolder)
    {
      if (_catalog != null || gameFolder == null || !Directory.Exists(gameFolder)) return;
      string language = _language;
      try
      {
        _catalog = await Task.Run(() => GtaVIStoryTexts.Load(gameFolder, language));
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or System.Xml.XmlException)
      {
        ShowInfo(InfoBarSeverity.Warning, "Mission names not read", "SparkIV reads the missions and their names from the game in " + gameFolder + ": " + ex.Message);
      }
    }

    private GtaVIStoryGraph? _graph;
    private string? _graphError;

    /// <summary>Reads the story graph from the game (once); false when it is not there.</summary>
    private async Task<bool> LoadGraphAsync()
    {
      string? gameFolder = GameFolder();
      if (_graph != null) return true;
      if (gameFolder == null || !Directory.Exists(gameFolder))
      {
        _graphError = "The game's folder is not known (set it in Settings).";
        return false;
      }
      try
      {
        _graph = await Task.Run(() => GtaVIStoryTexts.LoadGraph(gameFolder));
        _graphError = null;
        return true;
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or KeyNotFoundException)
      {
        _graphError = "The story graph was not read from " + gameFolder + ": " + ex.Message;
        return false;
      }
    }

    private static string ChapterName(int chapter) => chapter switch
    {
      0 => "Prologue",
      _ => "Chapter " + chapter.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>The state of each story mission in the open save (null when it is not known).</summary>
    private Func<GtaVIMission, MissionProgress>? _stateOf;

    private void ShowStory()
    {
      _stateOf = null;
      ShowStoryProgress();
      ShowPlay();
    }

    private void ShowStoryProgress()
    {
      MissionPanel.Children.Clear();
      StoryHeadline.Text = "";
      StoryFacts.Text = "";
      StoryHelp.Text = "";
      if (_save == null) return;
      if (_save.Type != 1)
      {
        StoryHeadline.Text = "This is no story save";
        StoryFacts.Text = _save.Type == 3 ? "It is the player profile (it holds no missions). Choose a story save on the left."
                                          : "It holds the game's settings. Choose a story save on the left.";
        return;
      }
      if (_save.Document == null)
      {
        StoryHeadline.Text = "The save is not read yet";
        StoryFacts.Text = "A story save is read with GTA VI's executable. Choose it when SparkIV asks, or set the game's folder in Settings.";
        return;
      }
      if (_catalog == null)
      {
        StoryHeadline.Text = "The missions are not known";
        StoryFacts.Text = "SparkIV reads the mission list and the mission names from your game (common.rpf and data.rpf). Set the game's folder in Settings, then Reload.";
        return;
      }
      SaveStoryProgress progress;
      try
      {
        progress = new SaveStoryProgress(_save, _catalog);
      }
      catch (InvalidOperationException ex)
      {
        StoryHeadline.Text = "No story progress found";
        StoryFacts.Text = ex.Message;
        return;
      }

      // A story mission the save has no record of, before one that is done, was played (the game keeps some
      // missions elsewhere: its story summary shows them).
      var storyOnly = _catalog.Story.Where(m => !m.IsOptional).ToList();
      int lastPassed = storyOnly.FindLastIndex(m => progress.Progress(m) == MissionProgress.Passed);
      var inferred = new HashSet<GtaVIMission>(storyOnly.Take(Math.Max(0, lastPassed)).Where(m => progress.Progress(m) == MissionProgress.NotReached));
      // what the story graph offers now is open, whatever the records say
      var open = _graph != null ? SaveStoryJump.OpenMissions(_save, _graph, _catalog) : new HashSet<GtaVIMission>();
      MissionProgress StateOf(GtaVIMission m)
      {
        if (inferred.Contains(m)) return MissionProgress.Passed;
        var p = progress.Progress(m);
        return p == MissionProgress.NotReached && open.Contains(m) ? MissionProgress.Available : p;
      }
      _stateOf = StateOf;

      var next = _catalog.Story.Where(m => !m.IsOptional && StateOf(m) == MissionProgress.Available).ToList();
      var named = progress.Named;
      // the chapter of the next story mission (the chapter flags are set by the missions' scripts, which a save moved on has not run)
      int chapter = next.Count > 0 && next.Max(m => m.Chapter) > progress.Flags.Chapter ? next.Max(m => m.Chapter) : progress.Flags.Chapter;
      StoryHeadline.Text = next.Count > 0 ? "Next: " + string.Join(" or ", next.Select(m => "“" + m.Title + "”")) : "No story mission is open";
      var facts = new StringBuilder();
      facts.Append(ChapterName(chapter));
      if (named != null) facts.Append("  ·  last mission: " + named.Title);
      facts.Append("  ·  " + Math.Floor(_save.Percent).ToString("0", CultureInfo.CurrentCulture) + " % complete (as the load menu shows it)");
      int required = storyOnly.Count;
      int passed = storyOnly.Count(m => StateOf(m) == MissionProgress.Passed);
      facts.Append("  ·  " + passed + " of " + required + " story missions done");
      StoryFacts.Text = facts.ToString();
      StoryHelp.Text = "The story missions by chapter, as this save records them, with the game's own names. Chapters 1 to 3 and the " +
                       "start of chapter 4 are in the order of the game's story summary (pause menu, Progress); the rest in the order of its mission list. " +
                       "To play a mission of your choice, use “Play a mission”.";

      string filter = MissionFilter.Text.Trim();
      bool showOptional = ShowOptional.IsChecked == true;
      foreach (var group in _catalog.Story.GroupBy(m => m.Chapter))
      {
        var missions = group.Where(m => (showOptional || !m.IsOptional) &&
                                        (filter.Length == 0 || m.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                                         m.Id.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();
        if (missions.Count == 0) continue;
        int done = group.Count(m => !m.IsOptional && StateOf(m) == MissionProgress.Passed);
        int all = group.Count(m => !m.IsOptional);
        MissionPanel.Children.Add(new TextBlock
        {
          Text = ChapterName(group.Key) + "  (" + done + " of " + all + " done)",
          Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
          Margin = new Thickness(0, 14, 0, 4),
        });
        foreach (var m in missions)
        {
          MissionPanel.Children.Add(MissionRow(m, StateOf(m), inferred: inferred.Contains(m)));
        }
      }

      // What else the mission system keeps: strangers, side jobs, collectibles, shops … that have a name in the game's texts.
      if (_catalog.Text is Func<uint, string?> text)
      {
        var others = progress.Others(text)
          .Where(o => filter.Length == 0 || o.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
          .OrderByDescending(o => o.Passed).ThenBy(o => o.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (others.Count > 0 && showOptional)
        {
          MissionPanel.Children.Add(new TextBlock
          {
            Text = "Other missions and activities  (" + others.Count(o => o.Passed) + " of " + others.Count + " done)",
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            Margin = new Thickness(0, 14, 0, 4),
          });
          MissionPanel.Children.Add(new TextBlock
          {
            Text = "Strangers, side jobs, places and shops the save has a record of (only those it has met so far).",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
          });
          foreach (var (hash, otherTitle, otherPassed) in others)
          {
            string? code = SaveNames.Find(hash);
            string description = code != null ? text(GtaVIMissionCatalog.Joaat("prog_" + code + "_desc_replay")) ?? "" : "";
            var m = new GtaVIMission { Id = code?.ToUpperInvariant() ?? "0x" + hash.ToString("X8", CultureInfo.InvariantCulture), Hash = hash, Title = otherTitle, Description = description };
            MissionPanel.Children.Add(MissionRow(m, otherPassed ? MissionProgress.Passed : MissionProgress.Available, other: true));
          }
        }
      }
    }

    #region Play a mission

    /// <summary>Why no mission can be chosen for the open save, or null when one can.</summary>
    private string? PlayBlocker()
    {
      if (_save == null) return "Choose a save on the left first. Its money, cars, weapons and clothes are kept in the new save.";
      if (_save.Type != 1) return "This is not a story save (it is the " + (_save.Type == 3 ? "player profile" : "settings") + "). Choose a story save on the left.";
      if (_save.Document == null) return "The save is not read yet: SparkIV needs GTA VI's executable for it. Choose it when SparkIV asks, or set the game's folder in Settings.";
      if (_catalog == null) return "SparkIV reads the missions from your game. Set the game's folder in Settings, then press Reload.";
      if (_graph == null) return _graphError ?? "The story is being read from your game …";
      if (!SaveStoryJump.Matches(_save, _graph)) return "This save is from another version of the game than the one in your game folder.";
      return null;
    }

    private void ShowPlay()
    {
      var selected = (PlayList.SelectedItem as PlayMissionItem)?.Mission;
      PlayList.ItemsSource = null;
      string? blocker = PlayBlocker();
      if (blocker != null || _catalog == null || _stateOf == null)
      {
        PlayIntro.Text = blocker ?? "The story of this save is not read.";
        UpdatePlayChoice();
        return;
      }
      PlayIntro.Text = "Choose a story mission and press “Create the save”. SparkIV writes a new save in which that mission is the next one to play, " +
                       "whether it comes before or after where you are now. Your money, cars, weapons and clothes come from “" + (_slot?.Title ?? "this save") +
                       "”. Then load the new save in the game: pause menu, Game, Load.";
      string filter = PlayFilter.Text.Trim();
      var items = new List<PlayMissionItem>();
      foreach (var m in _catalog.Story.Where(m => !m.IsOptional))
      {
        if (filter.Length > 0 && !m.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase) &&
            !m.Description.Contains(filter, StringComparison.CurrentCultureIgnoreCase) && !m.Id.Contains(filter, StringComparison.OrdinalIgnoreCase))
          continue;
        var state = _stateOf(m);
        string status = state switch
        {
          MissionProgress.Passed => "played",
          MissionProgress.Available => "next in this save",
          _ => "not played yet",
        };
        items.Add(new PlayMissionItem
        {
          Mission = m,
          Title = m.Title.Length > 0 ? m.Title : m.Id,
          Detail = ChapterName(m.Chapter) + "  ·  " + status,
          Description = m.Description,
          Glyph = state switch { MissionProgress.Passed => "", MissionProgress.Available => "", _ => "" },
        });
      }
      PlayList.ItemsSource = items;
      if (selected != null && items.FirstOrDefault(i => i.Mission == selected) is PlayMissionItem again) PlayList.SelectedItem = again;
      // show where the save is: its next mission
      if ((PlayList.SelectedItem as PlayMissionItem ?? items.FirstOrDefault(i => _stateOf(i.Mission) == MissionProgress.Available)) is PlayMissionItem here)
        PlayList.ScrollIntoView(here, ScrollIntoViewAlignment.Leading);
      UpdatePlayChoice();
    }

    private void UpdatePlayChoice()
    {
      var item = PlayList.SelectedItem as PlayMissionItem;
      bool can = item != null && PlayBlocker() == null && _cipher != null && _exePath != null;
      PlayButton.IsEnabled = can;
      PlayChoice.Text = item == null ? "Choose a mission in the list."
        : "The new save starts with “" + item.Title + "” (" + ChapterName(item.Mission.Chapter) + "). The story missions before it count as played, those after it as not played.";
    }

    private void PlayFilter_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
      if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowPlay();
    }

    private void PlayList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePlayChoice();

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
      if (PlayList.SelectedItem is PlayMissionItem item) JumpTo(item.Mission);
    }

    #endregion

    private UIElement MissionRow(GtaVIMission mission, MissionProgress state, bool other = false, bool inferred = false, Action? jump = null)
    {
      var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(6) };
      row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      if (state == MissionProgress.Available) row.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["LayerFillColorDefaultBrush"];

      var (glyph, label, brush) = state switch
      {
        MissionProgress.Passed => ("", "Done", "SystemFillColorSuccessBrush"),
        MissionProgress.Available => ("", other ? "Open" : "Next", "AccentTextFillColorPrimaryBrush"),
        _ => ("", "Not played yet", "TextFillColorTertiaryBrush"),
      };
      var icon = new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0),
                                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[brush] };
      ToolTipService.SetToolTip(icon, label);
      row.Children.Add(icon);

      var text = new StackPanel { Spacing = 2 };
      var title = new TextBlock { Text = mission.Title.Length > 0 ? mission.Title : mission.Id, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
      if (state == MissionProgress.NotReached) title.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
      text.Children.Add(title);
      string tags = label + (inferred ? " (the save keeps no record of it, but a later story mission is done)" : "") +
                    (mission.IsOptional ? "  ·  side mission" : "") + "  ·  " + mission.Id;
      text.Children.Add(new TextBlock { Text = tags, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
      if (mission.Description.Length > 0)
        text.Children.Add(new TextBlock { Text = mission.Description, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.WordEllipsis,
                                          Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
      Grid.SetColumn(text, 1);
      row.Children.Add(text);
      if (jump != null)
      {
        var button = new Button
        {
          Content = new StackPanel
          {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = "Play from here" } },
          },
          VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(button, "Write a save in which the story goes on at “" + (mission.Title.Length > 0 ? mission.Title : mission.Id) + "”");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Play from " + (mission.Title.Length > 0 ? mission.Title : mission.Id));
        button.Click += (sender, args) => jump();
        Grid.SetColumn(button, 2);
        row.Children.Add(button);
      }
      return row;
    }

    /// <summary>
    /// Writes a save in which the story goes on at <paramref name="target"/>: the open save's story played on to it
    /// (the story graph's state, the flags and mission records on the way), into a free slot, else as the open
    /// save's next version (the version before is backed up).
    /// </summary>
    private async void JumpTo(GtaVIMission target)
    {
      if (_save == null || _slot == null || _graph == null || _catalog == null || _cipher == null || _exePath == null) return;
      if (_changed && !await ConfirmDiscardAsync()) return;
      var slot = _slot;
      var graph = _graph;
      var catalog = _catalog;
      var cipher = _cipher;
      string exePath = _exePath;
      string title = target.Title.Length > 0 ? target.Title : target.Id;
      string? parent = Path.GetDirectoryName(slot.Folder);
      var siblings = SlotList.ItemsSource is List<SaveSlot> all ? all : new List<SaveSlot>();
      string? free = parent == null ? null : SaveSlot.FreeSlotName(siblings.Where(s => string.Equals(Path.GetDirectoryName(s.Folder), parent, StringComparison.OrdinalIgnoreCase)).Select(s => s.Name));
      if (free == null && slot.IsAutosave)
      {
        ShowInfo(InfoBarSeverity.Warning, "All save slots are in use",
                 "The new save needs a free slot (the autosave is not replaced: the game writes it again and again). Delete a save you do not need in the game's load menu, then press Reload here.");
        return;
      }

      var dialog = new ContentDialog
      {
        XamlRoot = Root.XamlRoot,
        Title = "Create a save that starts with “" + title + "”?",
        Content = new TextBlock
        {
          TextWrapping = TextWrapping.Wrap,
          Text = "The story missions before “" + title + "” count as played, those after it as not played. Your money, cars, weapons and " +
                 "clothes stay as they are in “" + slot.Title + "”; what the skipped missions would have given you is not added.\n\n" +
                 (free != null
                   ? "The new save goes into the free save slot " + free + ". Your save “" + slot.Title + "” is not changed."
                   : "All save slots are in use, so the new save replaces “" + slot.Title + "”. SparkIV keeps a copy of it in its backup folder.") +
                 "\n\nAfterwards, in the game: pause menu, Game, Load, “" + title + "”.\n\nExperimental: the last missions of the story cannot be chosen yet.",
        },
        PrimaryButtonText = "Create the save",
        CloseButtonText = "Cancel",
        DefaultButton = ContentDialogButton.Primary,
      };
      if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

      try
      {
        ShowInfo(InfoBarSeverity.Informational, "Creating the save …", "with “" + title + "” as the next mission");
        string backup = Path.Combine(Backups.Folder, "GTA VI saves", slot.Name, "v" + slot.Version + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        var (result, written) = await Task.Run(() =>
        {
          var (header, data) = slot.ReadBlobs();
          var save = SaveGame.Read(header, data, cipher);
          var r = SaveStoryJump.Apply(save, graph, catalog, target);
          if (!r.Reached) return (r, "");
          if (free != null) save.SetContainerName(free);
          var (newHeader, newData) = save.Write(cipher, body => ComputeMac(exePath, body));
          var check = SaveGame.Read(newHeader, newData, cipher);
          if (check.CheckHashes().Count > 0) throw new InvalidDataException("The written save does not check out: " + string.Join(", ", check.CheckHashes()));
          if (free != null && parent != null)
          {
            SaveSlot.WriteNewContainer(parent, free, newHeader, newData);
            return (r, free);
          }
          slot.BackUp(backup);
          int version = slot.WriteNextVersion(newHeader, newData);
          return (r, slot.Name + " version " + version);
        });
        if (!result.Reached)
        {
          ShowInfo(InfoBarSeverity.Warning, "“" + title + "” cannot be chosen yet",
                   "SparkIV cannot lead the story to this mission yet (the story's end depends on choices made in missions). Nothing was written.");
          return;
        }
        string name = free ?? slot.Name;
        await LoadFolderAsync();
        if (SlotList.ItemsSource is List<SaveSlot> slots && slots.FirstOrDefault(s => s.Name == name) is SaveSlot again) SlotList.SelectedItem = again;
        ShowInfo(InfoBarSeverity.Success, "Done: “" + title + "” is your next mission",
                 "In the game: pause menu, Game, Load, “" + title + "” (" + written + ")." +
                 (free == null ? " Your previous save is kept in " + backup + "." : ""));
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
      {
        ShowInfo(InfoBarSeverity.Error, "Not written", ex.Message);
      }
    }

    private void MissionFilter_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
      if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowStory();
    }

    private void ShowOptional_Click(object sender, RoutedEventArgs e) => ShowStory();

    #endregion

    #region Story flags

    private SaveFlowFlags? _flags;

    private void ShowFlags()
    {
      FlagList.ItemsSource = null;
      _flags = _save?.Document is JsavDocument doc ? SaveFlags.Find(doc) : null;
      if (_flags == null)
      {
        FlagsInfo.Text = "This save has no story flags (only slot saves do).";
        return;
      }
      var set = _flags.Set;
      var items = new List<SaveFlagItem>();
      var listed = new HashSet<uint>();
      foreach (var kv in SaveFlags.Known())
      {
        if (!listed.Add(kv.Key)) continue;
        items.Add(new SaveFlagItem(kv.Key, kv.Value, set.Contains(kv.Key)));
      }
      foreach (uint h in set)
        if (listed.Add(h)) items.Add(new SaveFlagItem(h, SaveNames.Show(h), true));
      string filter = FlagFilter.Text.Trim();
      bool onlySet = OnlySetFlags.IsChecked == true;
      FlagList.ItemsSource = items.Where(i => (!onlySet || i.IsSet) && (filter.Length == 0 || i.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                                  .OrderByDescending(i => i.IsSet).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
      FlagsInfo.Text = set.Count + " flags are set in this save. The story scripts check these flags: a mission's are named \"flow\" + its " +
                       "script + a state (\"flowintroprologuecomplete\", \"flowbankheistfinaleopen\"), a chapter's \"flowchapter2\", " +
                       "\"flowchapter2complete\". Setting a mission's \"complete\" flag marks it done for the scripts that check it; what " +
                       "else the game keeps of a mission (its records, the next mission's trigger) is not changed. Experimental.";
    }

    private void FlagFilter_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
      if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowFlags();
    }

    private void OnlySetFlags_Click(object sender, RoutedEventArgs e) => ShowFlags();

    private void Flag_Click(object sender, RoutedEventArgs e)
    {
      if (_flags == null || sender is not CheckBox box || box.DataContext is not SaveFlagItem item) return;
      bool on = box.IsChecked == true;
      _flags.Change(item.Hash, on);
      item.IsSet = on;
      _changed = true;
      SaveButton.IsEnabled = true;
      FlagsInfo.Text = _flags.Set.Count + " flags are set (changed; not saved yet).";
    }

    #endregion

    #region Blocks

    private void ShowBlocks()
    {
      BlockTree.RootNodes.Clear();
      if (_save?.Document is not JsavDocument doc) return;
      string filter = BlockFilter.Text.Trim();
      foreach (var block in doc.Blocks)
      {
        var item = SaveTreeItem.ForBlock(block);
        if (filter.Length > 0 && item.Label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
        BlockTree.RootNodes.Add(new TreeViewNode { Content = item, HasUnrealizedChildren = true });
      }
    }

    private void BlockFilter_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
      if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowBlocks();
    }

    private void BlockTree_Expanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
      if (!args.Node.HasUnrealizedChildren || args.Node.Content is not SaveTreeItem item) return;
      args.Node.HasUnrealizedChildren = false;
      foreach (var child in item.Children())
        args.Node.Children.Add(new TreeViewNode { Content = child, HasUnrealizedChildren = child.HasChildren });
    }

    private void BlockTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
      var node = args.InvokedItem as TreeViewNode ?? sender.NodeFromContainer(sender.ContainerFromItem(args.InvokedItem));
      var item = (node?.Content ?? args.InvokedItem) as SaveTreeItem;
      _selected = item;
      ShowDetail(item);
    }

    private void ShowDetail(SaveTreeItem? item)
    {
      ValueBox.Visibility = Visibility.Collapsed;
      BoolBox.Visibility = Visibility.Collapsed;
      ApplyButton.Visibility = Visibility.Collapsed;
      ValueHint.Text = "";
      if (item == null)
      {
        DetailTitle.Text = "Choose a value in the tree";
        DetailPath.Text = "";
        DetailInfo.Text = "";
        return;
      }
      DetailTitle.Text = item.KeyText;
      DetailPath.Text = item.PathText;
      DetailInfo.Text = item.Description;
      switch (item.Kind)
      {
        case SaveValueKind.Bool:
          BoolBox.SelectedIndex = item.Raw == "true" ? 1 : 0;
          BoolBox.Visibility = Visibility.Visible;
          ApplyButton.Visibility = Visibility.Visible;
          break;
        case SaveValueKind.Integer:
        case SaveValueKind.Float:
        case SaveValueKind.Text:
        case SaveValueKind.Hash:
          ValueBox.Text = item.Kind == SaveValueKind.Hash ? item.HashText : item.Raw;
          ValueBox.Visibility = Visibility.Visible;
          ApplyButton.Visibility = Visibility.Visible;
          ValueHint.Text = item.Kind switch
          {
            SaveValueKind.Integer => "A whole number.",
            SaveValueKind.Float => "A number with a decimal point.",
            SaveValueKind.Hash => "A name (hashed as the game does) or a hash as 0x12345678.",
            _ => "Text.",
          };
          break;
      }
    }

    private void ValueBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
      if (e.Key == Windows.System.VirtualKey.Enter)
      {
        Apply_Click(sender, new RoutedEventArgs());
        e.Handled = true;
      }
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
      if (_selected == null) return;
      string text = _selected.Kind == SaveValueKind.Bool ? (BoolBox.SelectedIndex == 1 ? "true" : "false") : ValueBox.Text.Trim();
      if (!_selected.TrySet(text, out string error))
      {
        ValueHint.Text = error;
        return;
      }
      _changed = true;
      SaveButton.IsEnabled = true;
      // the tree shows the new value: a value has no children, so its node is replaced by a new one
      foreach (var node in AllNodes(BlockTree.RootNodes).ToList())
      {
        if (!ReferenceEquals(node.Content, _selected)) continue;
        var siblings = node.Parent?.Children;
        int at = siblings?.IndexOf(node) ?? -1;
        if (siblings != null && at >= 0)
        {
          var fresh = new TreeViewNode { Content = _selected, HasUnrealizedChildren = false };
          siblings[at] = fresh;
          BlockTree.SelectedNode = fresh;
        }
        break;
      }
      ShowDetail(_selected);
      ValueHint.Text = "Changed; not saved yet.";
    }

    private static IEnumerable<TreeViewNode> AllNodes(IList<TreeViewNode> nodes)
    {
      foreach (var n in nodes)
      {
        yield return n;
        foreach (var c in AllNodes(n.Children)) yield return c;
      }
    }

    #endregion

    #region Saving

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
      if (_save == null || _slot == null || _cipher == null || _exePath == null) return;
      SaveButton.IsEnabled = false;
      try
      {
        var save = _save;
        var slot = _slot;
        string exePath = _exePath;
        var cipher = _cipher;
        string backup = Path.Combine(Backups.Folder, "GTA VI saves", slot.Name, "v" + slot.Version + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        int version = await Task.Run(() =>
        {
          var (header, data) = save.Write(cipher, body => ComputeMac(exePath, body));
          // the game checks what it reads: read the new blobs back before they are written
          var check = SaveGame.Read(header, data, cipher);
          if (check.CheckHashes().Count > 0) throw new InvalidDataException("The written save does not check out: " + string.Join(", ", check.CheckHashes()));
          slot.BackUp(backup);
          return slot.WriteNextVersion(header, data);
        });
        _changed = false;
        ShowInfo(InfoBarSeverity.Success, "Saved", "Written as version " + version + " of " + slot.Name + ". The version before is kept in " + backup + ".");
        string name = slot.Name;
        await LoadFolderAsync();
        if (SlotList.ItemsSource is List<SaveSlot> slots && slots.FirstOrDefault(s => s.Name == name) is SaveSlot again) SlotList.SelectedItem = again;
        ShowInfo(InfoBarSeverity.Success, "Saved", "Written as version " + version + " of " + name + ". The version before is kept in " + backup + ".");
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
      {
        SaveButton.IsEnabled = true;
        ShowInfo(InfoBarSeverity.Error, "Not saved", ex.Message);
      }
    }

    /// <summary>
    /// The save's authentication code, computed by the game's own code from the executable. That runs in a SparkIV
    /// process of its own ("SparkIV gtavi-save-mac"), so nothing of the game is loaded into this one.
    /// </summary>
    private static byte[] ComputeMac(string exePath, byte[] data)
    {
      string temp = Path.Combine(Path.GetTempPath(), "sparkiv-save-" + Guid.NewGuid().ToString("N") + ".bin");
      System.IO.File.WriteAllBytes(temp, data);
      try
      {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SparkIV.exe"))
        {
          UseShellExecute = false,
          RedirectStandardOutput = true,
          RedirectStandardError = true,
          CreateNoWindow = true,
        };
        start.ArgumentList.Add("gtavi-save-mac");
        start.ArgumentList.Add(exePath);
        start.ArgumentList.Add(temp);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("SparkIV could not be started for the save code.");
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(60000)) throw new InvalidOperationException("The save code did not finish.");
        if (process.ExitCode != 0) throw new InvalidOperationException("The save code failed: " + error.Trim());
        string hex = output.Trim();
        if (hex.Length != 64) throw new InvalidOperationException("The save code gave no result: " + (error.Trim().Length > 0 ? error.Trim() : hex));
        return Convert.FromHexString(hex);
      }
      finally
      {
        try { System.IO.File.Delete(temp); } catch (IOException) { }
      }
    }

    #endregion
  }

  /// <summary>A story mission in the list of "Play a mission".</summary>
  public sealed class PlayMissionItem
  {
    public GtaVIMission Mission { get; init; } = new GtaVIMission();
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Description { get; init; } = "";
    public string Glyph { get; init; } = "";

    /// <summary>What the list item is called (screen readers, UI automation).</summary>
    public override string ToString() => Title + ", " + Detail;
  }

  /// <summary>A save container's newest version in a saves folder.</summary>
  public sealed class SaveSlot
  {
    public string Folder { get; private set; } = "";
    public string VersionFolder { get; private set; } = "";
    public long Version { get; private set; }
    public string Name { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public List<string> Blobs { get; private set; } = new List<string>();
    public DateTime Written { get; private set; }
    public string Title { get; private set; } = "";
    public string Detail { get; private set; } = "";

    /// <summary>A slot save (story progress), not the player profile or the settings.</summary>
    public bool IsSlotSave { get; private set; }

    /// <summary>What the header says the game's load menu shows: the mission's UniqueMissionIndex and the completion.</summary>
    public int MissionIndex { get; private set; }
    public float Percent { get; private set; }

    /// <summary>The autosave slot (the game's last slot, SARC0015).</summary>
    public bool IsAutosave => Name.Equals("SARC0015", StringComparison.OrdinalIgnoreCase);

    /// <summary>Names a slot save as the game's load menu does: the mission's title in the language read, and the completion.</summary>
    public void NameAfter(GtaVIMissionCatalog? catalog)
    {
      if (!IsSlotSave) return;
      string? mission = catalog?.ByIndex(MissionIndex) is GtaVIMission m && m.Title.Length > 0 ? m.Title : null;
      Title = (IsAutosave ? "Autosave: " : "") + (mission ?? _headerTitle) + " (" + Percent.ToString("0", CultureInfo.CurrentCulture) + " %)";
    }

    private string _headerTitle = "";

    /// <summary>What the list item is called (screen readers, UI automation).</summary>
    public override string ToString() => Title;

    /// <summary>
    /// Every container below <paramref name="root"/>: a folder with version folders "v1", "v2" ..., each holding the
    /// blobs ("0", "1" ...) and a manifest (u32-length-prefixed strings: name, display name, blob names). Slot saves
    /// first, newest first.
    /// </summary>
    public static List<SaveSlot> FindAll(string root)
    {
      var list = new List<SaveSlot>();
      foreach (string dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
      {
        var versions = Directory.EnumerateDirectories(dir, "v*")
          .Select(v => (path: v, n: long.TryParse(Path.GetFileName(v).Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : -1))
          .Where(v => v.n > 0 && System.IO.File.Exists(Path.Combine(v.path, "manifest")))
          .OrderByDescending(v => v.n)
          .ToList();
        if (versions.Count == 0) continue;
        var slot = new SaveSlot { Folder = dir, VersionFolder = versions[0].path, Version = versions[0].n };
        try
        {
          var names = ReadManifest(System.IO.File.ReadAllBytes(Path.Combine(slot.VersionFolder, "manifest")));
          if (names.Count < 2) continue;
          slot.Name = names[0];
          slot.DisplayName = names[1];
          slot.Blobs = names.Skip(2).ToList();
          slot.Written = Directory.GetLastWriteTime(slot.VersionFolder);
          int h = slot.Blobs.IndexOf(SaveGame.HeaderBlobName);
          string kind = "";
          if (h >= 0 && System.IO.File.Exists(Path.Combine(slot.VersionFolder, h.ToString(CultureInfo.InvariantCulture))))
          {
            byte[] header = System.IO.File.ReadAllBytes(Path.Combine(slot.VersionFolder, h.ToString(CultureInfo.InvariantCulture)));
            if (header.Length == SaveGame.HeaderBlobSize)
            {
              int end = 0x24;
              while (end + 1 < 0x124 && (header[end] != 0 || header[end + 1] != 0)) end += 2;
              slot.Title = Encoding.Unicode.GetString(header, 0x24, end - 0x24);
              slot.MissionIndex = header[0x19];
              int points = (int)((BitConverter.ToUInt32(header, 0x18) >> 16) & 0x1FF);
              slot.Percent = (float)Math.Floor(points * 100.0 / SaveGame.CompletionPointsTotal);
            }
          }
          int d = slot.Blobs.IndexOf(SaveGame.DataBlobName);
          if (d >= 0)
          {
            string dataPath = Path.Combine(slot.VersionFolder, d.ToString(CultureInfo.InvariantCulture));
            if (System.IO.File.Exists(dataPath))
            {
              using var s = System.IO.File.OpenRead(dataPath);
              var head = new byte[SaveGame.DataHeaderSize];
              if (s.Read(head, 0, head.Length) == head.Length)
              {
                int type = BitConverter.ToInt32(head, 8);
                kind = type switch { 1 => "story save", 2 => "settings", 3 => "player profile", _ => "" };
                slot.IsSlotSave = type == 1;
              }
            }
          }
          if (!slot.IsSlotSave)
          {
            slot.MissionIndex = 0;
            slot.Percent = 0;
          }
          if (slot.Title.Length == 0) slot.Title = slot.DisplayName.Length > 0 ? slot.DisplayName : slot.Name;
          slot._headerTitle = slot.Title;
          slot.NameAfter(null);
          slot.Detail = slot.Name + (kind.Length > 0 ? "  ·  " + kind : "") + "  ·  " + slot.Written.ToString("g", CultureInfo.CurrentCulture);
          list.Add(slot);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
      }
      return list.OrderBy(s => s.IsSlotSave ? 0 : 1).ThenByDescending(s => s.Written).ToList();
    }

    private static List<string> ReadManifest(byte[] b)
    {
      var names = new List<string>();
      int at = 0;
      while (at + 4 <= b.Length)
      {
        int n = BitConverter.ToInt32(b, at);
        at += 4;
        if (n < 0 || at + n > b.Length) break;
        names.Add(Encoding.UTF8.GetString(b, at, n));
        at += n;
      }
      return names;
    }

    public (byte[] header, byte[] data) ReadBlobs()
    {
      int h = Blobs.IndexOf(SaveGame.HeaderBlobName), d = Blobs.IndexOf(SaveGame.DataBlobName);
      if (h < 0 || d < 0) throw new InvalidDataException("This container has no save header and data.");
      return (System.IO.File.ReadAllBytes(Path.Combine(VersionFolder, h.ToString(CultureInfo.InvariantCulture))),
              System.IO.File.ReadAllBytes(Path.Combine(VersionFolder, d.ToString(CultureInfo.InvariantCulture))));
    }

    /// <summary>
    /// The first of the game's save slots SARC0000 … SARC0014 that <paramref name="used"/> does not name (SARC0015 is
    /// the autosave; the game lists 16 slots), or null when all are used.
    /// </summary>
    public static string? FreeSlotName(IEnumerable<string> used)
    {
      var taken = new HashSet<string>(used, StringComparer.OrdinalIgnoreCase);
      for (int i = 0; i < 15; i++)
      {
        string name = "SARC" + i.ToString("D4", CultureInfo.InvariantCulture);
        if (!taken.Contains(name)) return name;
      }
      return null;
    }

    /// <summary>
    /// Writes a new container for a slot save: the folder "&lt;name&gt;~&lt;FNV-1a 64 of the name&gt;" in
    /// <paramref name="parent"/>, its version 1 with the data (blob 0), the header (blob 1) and the manifest.
    /// </summary>
    public static void WriteNewContainer(string parent, string name, byte[] header, byte[] data)
    {
      ulong h = 0xCBF29CE484222325UL;
      foreach (byte b in Encoding.ASCII.GetBytes(name))
      {
        h ^= b;
        h *= 0x100000001B3UL;
      }
      string folder = Path.Combine(parent, name + "~" + h.ToString("x16", CultureInfo.InvariantCulture));
      if (Directory.Exists(folder)) throw new IOException(folder + " is there already.");
      string staged = Path.Combine(folder, "v1.new");
      Directory.CreateDirectory(staged);
      System.IO.File.WriteAllBytes(Path.Combine(staged, "0"), data);
      System.IO.File.WriteAllBytes(Path.Combine(staged, "1"), header);
      var manifest = new MemoryStream();
      foreach (string s in new[] { name, name, SaveGame.DataBlobName, SaveGame.HeaderBlobName })
      {
        byte[] b = Encoding.UTF8.GetBytes(s);
        manifest.Write(BitConverter.GetBytes(b.Length));
        manifest.Write(b);
      }
      System.IO.File.WriteAllBytes(Path.Combine(staged, "manifest"), manifest.ToArray());
      Directory.Move(staged, Path.Combine(folder, "v1"));
    }

    /// <summary>Copies the current version's files into <paramref name="folder"/>.</summary>
    public void BackUp(string folder)
    {
      Directory.CreateDirectory(folder);
      foreach (string file in Directory.EnumerateFiles(VersionFolder))
        System.IO.File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: false);
    }

    /// <summary>
    /// Writes the next version folder as the game's save system does: files into "v&lt;n&gt;.new", then renamed. The
    /// other blobs and the manifest are copied from the current version. Returns the new version number.
    /// </summary>
    public int WriteNextVersion(byte[] header, byte[] data)
    {
      long next = Version + 1;
      while (Directory.Exists(Path.Combine(Folder, "v" + next))) next++;
      string target = Path.Combine(Folder, "v" + next);
      string staged = target + ".new";
      if (Directory.Exists(staged)) throw new IOException(staged + " is in the way.");
      Directory.CreateDirectory(staged);
      for (int i = 0; i < Blobs.Count; i++)
      {
        string name = i.ToString(CultureInfo.InvariantCulture);
        string to = Path.Combine(staged, name);
        if (Blobs[i] == SaveGame.HeaderBlobName) System.IO.File.WriteAllBytes(to, header);
        else if (Blobs[i] == SaveGame.DataBlobName) System.IO.File.WriteAllBytes(to, data);
        else System.IO.File.Copy(Path.Combine(VersionFolder, name), to);
      }
      System.IO.File.Copy(Path.Combine(VersionFolder, "manifest"), Path.Combine(staged, "manifest"));
      Directory.Move(staged, target);
      return (int)next;
    }
  }
}
