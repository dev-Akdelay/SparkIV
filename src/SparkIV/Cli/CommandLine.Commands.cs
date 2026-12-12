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
using System.Text;
using RageLib.FileSystem.Common;
using SparkIV.WinUI.Model;
using SparkIV.WinUI.Services;
using SparkIV.WinUI.Viewers;
using Directory = RageLib.FileSystem.Common.Directory;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Cli
{
  internal static partial class CommandLine
  {
    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>An archive given as a file in an archive stands for what is in it.</summary>
    private static CliEntry Inside(CliEntry entry, CliSession session) =>
      entry.File is File f && Volumes.IsArchiveName(f.Name) ? session.OpenNested(entry) : entry;

    #region list

    private static int List(Arguments arguments, CliSession session)
    {
      bool recursive = arguments.Flag("recursive", "r");
      bool longForm = arguments.Flag("long", "l");
      bool archives = arguments.Flag("archives");
      var entries = Entries(arguments, session);
      var output = Console.Out;
      int failed = 0;
      foreach (var given in entries)
      {
        try
        {
          var entry = given.Directory != null ? given : Inside(given, session);
          if (entry.Directory is not Directory directory)
          {
            output.WriteLine(Line(entry.File!, given.Path, longForm));
            continue;
          }
          if (entries.Count > 1)
          {
            output.WriteLine(given.Path + ":");
          }
          ListFolder(entry, directory, "", recursive, longForm, archives, session, output, ref failed);
          if (entries.Count > 1)
          {
            output.WriteLine();
          }
        }
        catch (Exception ex) when (ex is not CliException)
        {
          failed++;
          Fail(given.Path, ex);
        }
      }
      return failed == 0 ? Ok : SomeFailed;
    }

    private static void ListFolder(CliEntry at, Directory directory, string prefix, bool recursive, bool longForm, bool archives,
                                   CliSession session, TextWriter output, ref int failed)
    {
      foreach (var o in directory.OrderBy(o => o.IsDirectory ? 0 : 1).ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase))
      {
        string path = prefix + o.Name;
        if (o is Directory sub)
        {
          output.WriteLine(longForm ? "".PadLeft(15) + "  " + "".PadLeft(15) + "  " + "Folder".PadRight(28) + "  " + path + "\\" : path + "\\");
          if (recursive)
          {
            ListFolder(at.Child(sub), sub, path + "\\", true, longForm, archives, session, output, ref failed);
          }
          continue;
        }
        var file = (File)o;
        output.WriteLine(Line(file, path, longForm));
        if (recursive && archives && Volumes.IsArchiveName(file.Name))
        {
          try
          {
            var nested = session.OpenNested(at.Child(file));
            ListFolder(nested, nested.Directory!, path + "\\", true, longForm, true, session, output, ref failed);
          }
          catch (Exception ex) when (ex is not CliException)
          {
            failed++;
            Fail(at.Path + "\\" + path, ex);
          }
        }
      }
    }

    private static string Line(File file, string path, bool longForm)
    {
      if (!longForm)
      {
        return path;
      }
      string detail = !string.IsNullOrEmpty(file.Detail) ? file.Detail : file.IsResource ? "resource " + file.ResourceType : "";
      return N(file.Size).PadLeft(15) + "  " + (file.IsCompressed ? N(file.CompressedSize) : "").PadLeft(15) + "  " +
             FileTypes.ForFile(file.Name).Name.PadRight(28) + "  " + path + (detail.Length > 0 ? "   (" + detail + ")" : "");
    }

    #endregion

    #region info

    private static int Info(Arguments arguments, CliSession session)
    {
      var output = Console.Out;
      int failed = 0;
      foreach (var entry in Entries(arguments, session))
      {
        output.WriteLine(entry.Path);
        try
        {
          if (entry.Directory is Directory directory)
          {
            var files = AllFiles(directory).ToList();
            output.WriteLine("  folder          " + Count(files.Count, "file", "files") + ", " + N(files.Sum(f => f.Size)) + " bytes, " +
                             Count(directory.Count(o => o.IsDirectory), "folder", "folders") + " in it");
            if (entry.IsVolumeRoot)
            {
              output.WriteLine("  read as         " + entry.Volume.FileSystem.GetType().Name + (Volumes.IsReadOnly(entry.Volume) ? " (can't be changed)" : ""));
            }
            output.WriteLine();
            continue;
          }
          var file = entry.File!;
          output.WriteLine("  type            " + FileTypes.ForFile(file.Name).Name);
          output.WriteLine("  size            " + N(file.Size) + " bytes" + (file.IsCompressed ? ", stored compressed in " + N(file.CompressedSize) : ""));
          if (file.IsResource)
          {
            output.WriteLine("  resource        " + file.ResourceType);
          }
          if (!string.IsNullOrEmpty(file.DetailLong))
          {
            output.WriteLine("  detail          " + file.DetailLong);
          }
          else if (!string.IsNullOrEmpty(file.Detail))
          {
            output.WriteLine("  detail          " + file.Detail);
          }
          if (file.NameConfidence != RageLib.Common.NameConfidence.Sure)
          {
            output.WriteLine("  name            recovered from its hash, " + file.NameConfidence.ToString().ToLowerInvariant());
          }
          if (Volumes.IsArchiveName(file.Name))
          {
            output.WriteLine("  archive         a path can go on into it (SparkIV list \"" + entry.Path + "\")");
          }
          var viewer = ViewerRegistry.Find(file.Name);
          if (viewer is IViewerExports exports)
          {
            object loaded = viewer.Load(file, file.GetData());
            try
            {
              var forms = exports.Exports(loaded);
              output.WriteLine("  export forms    " + (forms.Count == 0 ? "none (\"extract\" writes it as it is stored)" : ""));
              for (int i = 0; i < forms.Count; i++)
              {
                var f = forms[i];
                output.WriteLine("    " + f.Id.PadRight(12) + (f.IsFolder ? "folder" : f.Extension).PadRight(8) + f.Description + (i == 0 ? " (the default)" : ""));
              }
            }
            finally
            {
              (loaded as IDisposable)?.Dispose();
            }
          }
          else if (!Volumes.IsArchiveName(file.Name))
          {
            output.WriteLine("  export forms    none (\"extract\" writes it as it is stored)");
          }
        }
        catch (Exception ex) when (ex is not CliException)
        {
          failed++;
          output.WriteLine("  could not be read: " + ex.Message);
        }
        output.WriteLine();
      }
      return failed == 0 ? Ok : SomeFailed;
    }

    private static IEnumerable<File> AllFiles(Directory directory)
    {
      foreach (var o in directory)
      {
        if (o is File f)
        {
          yield return f;
        }
        else if (o is Directory d)
        {
          foreach (var inner in AllFiles(d))
          {
            yield return inner;
          }
        }
      }
    }

    #endregion

    #region extract

    private sealed class Tally
    {
      public int Written, Skipped, Failed;
    }

    private static int Extract(Arguments arguments, CliSession session)
    {
      string folder = OutputFolder(arguments);
      bool archives = arguments.Flag("archives");
      var tally = new Tally();
      var entries = Entries(arguments, session);
      foreach (var entry in entries)
      {
        int before = tally.Written;
        if (entry.IsVolumeRoot)
        {
          string top = TopFolder(entry, folder, entries.Count);
          foreach (var child in entry.Directory!)
          {
            ExtractEntry(entry.Child(child), top, archives, session, tally);
          }
        }
        else
        {
          ExtractEntry(entry, folder, archives, session, tally);
        }
        Progress(entry.Path + " -> " + Count(tally.Written - before, "file", "files"));
      }
      Progress(Count(tally.Written, "file", "files") + " written to " + folder + (tally.Failed > 0 ? ", " + tally.Failed + " failed" : "") + ".");
      return tally.Failed == 0 ? Ok : tally.Written > 0 ? SomeFailed : Error;
    }

    private static void ExtractEntry(CliEntry entry, string folder, bool archives, CliSession session, Tally tally)
    {
      try
      {
        if (entry.Entry is Directory directory)
        {
          string path = Path.Combine(folder, ViewerExport.SafeFileName(directory.Name));
          System.IO.Directory.CreateDirectory(path);
          foreach (var child in directory)
          {
            ExtractEntry(entry.Child(child), path, archives, session, tally);
          }
          return;
        }
        var file = entry.File!;
        if (archives && Volumes.IsArchiveName(file.Name))
        {
          // Unpacked into a folder of the archive's name in place of the archive.
          var nested = session.OpenNested(entry);
          string path = Path.Combine(folder, ViewerExport.SafeFileName(file.Name));
          System.IO.Directory.CreateDirectory(path);
          foreach (var child in nested.Directory!)
          {
            ExtractEntry(nested.Child(child), path, true, session, tally);
          }
          return;
        }
        tally.Written += Extraction.ExportEntry(file, folder);
      }
      catch (Exception ex) when (ex is not CliException)
      {
        tally.Failed++;
        Fail(entry.Path, ex);
      }
    }

    #endregion

    #region export

    private static int Export(Arguments arguments, CliSession session)
    {
      string folder = OutputFolder(arguments);
      string? form = arguments.Value("as");
      bool raw = arguments.Flag("raw");
      bool archives = arguments.Flag("archives");
      var tally = new Tally();
      var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      var entries = Entries(arguments, session);
      foreach (var entry in entries)
      {
        if (entry.IsVolumeRoot)
        {
          string top = TopFolder(entry, folder, entries.Count);
          foreach (var child in entry.Directory!)
          {
            ExportEntry(entry.Child(child), top, form, raw, archives, session, tally, used);
          }
        }
        else
        {
          ExportEntry(entry, folder, form, raw, archives, session, tally, used);
        }
      }
      Progress(Count(tally.Written, "file", "files") + " written to " + folder +
               (tally.Skipped > 0 ? ", " + Count(tally.Skipped, "file", "files") + " without " + (form == null ? "a readable form" : "the form \"" + form + "\"") + " left out" + (raw ? "" : " (--raw writes them as stored)") : "") +
               (tally.Failed > 0 ? ", " + tally.Failed + " failed" : "") + ".");
      return tally.Failed == 0 ? (tally.Written > 0 || tally.Skipped == 0 ? Ok : Error) : tally.Written > 0 ? SomeFailed : Error;
    }

    private static void ExportEntry(CliEntry entry, string folder, string? form, bool raw, bool archives, CliSession session, Tally tally, HashSet<string> used)
    {
      try
      {
        if (entry.Entry is Directory directory)
        {
          string path = Path.Combine(folder, ViewerExport.SafeFileName(directory.Name));
          System.IO.Directory.CreateDirectory(path);
          foreach (var child in directory)
          {
            ExportEntry(entry.Child(child), path, form, raw, archives, session, tally, used);
          }
          return;
        }
        var file = entry.File!;
        if (archives && Volumes.IsArchiveName(file.Name))
        {
          var nested = session.OpenNested(entry);
          string path = Path.Combine(folder, ViewerExport.SafeFileName(file.Name));
          System.IO.Directory.CreateDirectory(path);
          foreach (var child in nested.Directory!)
          {
            ExportEntry(nested.Child(child), path, form, raw, true, session, tally, used);
          }
          return;
        }

        var viewer = ViewerRegistry.Find(file.Name);
        if (viewer is not IViewerExports exports)
        {
          WriteRawOrSkip(entry, folder, raw, tally);
          return;
        }
        object loaded = viewer.Load(file, file.GetData());
        try
        {
          var forms = exports.Exports(loaded);
          var chosen = form == null ? forms.Take(1).ToList()
                     : form.Equals("all", StringComparison.OrdinalIgnoreCase) ? forms.ToList()
                     : forms.Where(f => f.Id.Equals(form, StringComparison.OrdinalIgnoreCase)).ToList();
          if (chosen.Count == 0)
          {
            WriteRawOrSkip(entry, folder, raw, tally);
            return;
          }
          string stem = ViewerExport.SafeFileName(Path.GetFileNameWithoutExtension(file.Name));
          foreach (var f in chosen)
          {
            string name = chosen.Count > 1 ? stem + " - " + f.Id : stem;
            string target = ViewerExport.UniquePath(folder, name, f.Extension, used);
            if (f.IsFolder)
            {
              System.IO.Directory.CreateDirectory(target);
            }
            try
            {
              int written = f.Write(loaded, target);
              tally.Written += written;
              Progress(entry.Path + " -> " + target + (f.IsFolder ? " (" + Count(written, "file", "files") + ")" : ""));
            }
            catch (ViewerExportIncompleteException ex)
            {
              tally.Written += ex.Written;
              tally.Failed++;
              Warn(entry.Path + " -> " + target + ": " + Count(ex.Written, "file", "files") + " written. " + ex.Message);
            }
          }
        }
        finally
        {
          (loaded as IDisposable)?.Dispose();
        }
      }
      catch (Exception ex) when (ex is not CliException)
      {
        tally.Failed++;
        Fail(entry.Path, ex);
      }
    }

    private static void WriteRawOrSkip(CliEntry entry, string folder, bool raw, Tally tally)
    {
      if (raw)
      {
        tally.Written += Extraction.ExportEntry(entry.Entry, folder);
        Progress(entry.Path + " -> " + Path.Combine(folder, entry.Entry.Name) + " (as stored)");
      }
      else
      {
        tally.Skipped++;
      }
    }

    #endregion

    #region show

    private static int Show(Arguments arguments, CliSession session)
    {
      string? form = arguments.Value("as");
      var entries = Entries(arguments, session);
      if (entries.Count != 1 || entries[0].File is not File file)
      {
        throw new CliException("\"show\" writes one file: give the path of one file.");
      }
      var viewer = ViewerRegistry.Find(file.Name);
      if (viewer is not IViewerExports exports)
      {
        throw new CliException(file.Name + " has no text form. \"SparkIV info\" lists what a file can be written as.");
      }
      object loaded = viewer.Load(file, file.GetData());
      try
      {
        var forms = exports.Exports(loaded).Where(f => f.IsText).ToList();
        var chosen = form == null ? forms.FirstOrDefault() : forms.FirstOrDefault(f => f.Id.Equals(form, StringComparison.OrdinalIgnoreCase));
        if (chosen == null)
        {
          throw new CliException(form == null
            ? file.Name + " has no text form. \"SparkIV info\" lists what it can be written as."
            : file.Name + " has no text form \"" + form + "\"; it has: " + (forms.Count == 0 ? "none" : string.Join(", ", forms.Select(f => f.Id))) + ".");
        }
        string temp = Path.Combine(Path.GetTempPath(), "SparkIV-" + Guid.NewGuid().ToString("N") + chosen.Extension);
        try
        {
          chosen.Write(loaded, temp);
          using var reader = new StreamReader(temp, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
          var output = Console.Out;
          char[] buffer = new char[1 << 16];
          int n;
          while ((n = reader.Read(buffer, 0, buffer.Length)) > 0)
          {
            output.Write(buffer, 0, n);
          }
          output.Flush();
        }
        finally
        {
          try { System.IO.File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
      }
      finally
      {
        (loaded as IDisposable)?.Dispose();
      }
      return Ok;
    }

    #endregion

    #region wav

    private static int Wav(Arguments arguments, CliSession session)
    {
      string folder = OutputFolder(arguments);
      var result = new AwcWaveExport.Result();
      var entries = Entries(arguments, session);
      foreach (var entry in entries)
      {
        session.PrepareGameOf(entry);
        int banks = result.Banks, tracks = result.Tracks;
        if (entry.IsVolumeRoot)
        {
          string top = TopFolder(entry, folder, entries.Count);
          foreach (var child in entry.Directory!)
          {
            AwcWaveExport.ExportEntry(session.Volumes, entry.Location, child, top, result, 0);
          }
        }
        else
        {
          AwcWaveExport.ExportEntry(session.Volumes, entry.Location, entry.Entry, folder, result, 0);
        }
        Progress(entry.Path + " -> " + Count(result.Banks - banks, "bank", "banks") + ", " + Count(result.Tracks - tracks, "track", "tracks"));
      }
      foreach (var error in result.Errors)
      {
        Console.Error.WriteLine(error);
      }
      if (result.Banks == 0)
      {
        Console.Error.WriteLine("No audio banks (.awc) found.");
        return Error;
      }
      Progress(Count(result.Banks, "bank", "banks") + ", " + Count(result.Tracks, "track", "tracks") + " written to " + folder + "." +
               (result.Skipped > 0 ? " " + Count(result.Skipped, "track", "tracks") + " that can't be converted yet left out." : "") +
               (result.Failed > 0 ? " " + result.Failed + " failed." : ""));
      return result.Failed == 0 ? Ok : SomeFailed;
    }

    #endregion

    #region import, replace-texture

    private static int Import(Arguments arguments, CliSession session)
    {
      bool yes = arguments.Flag("yes");
      if (arguments.Positional.Count < 2)
      {
        throw new CliException("Give the folder to import into and the files: SparkIV import <folder> <file>... --yes");
      }
      var targets = session.Resolve(arguments.Positional[0]);
      if (targets.Count != 1)
      {
        throw new CliException(arguments.Positional[0] + " stands for " + targets.Count + " places; give one folder.");
      }
      var target = Inside(targets[0], session);
      if (target.Directory is not Directory directory)
      {
        throw new CliException(target.Path + " is not a folder.");
      }
      if (Volumes.IsReadOnly(target.Volume))
      {
        throw new CliException(target.Path + " is in an archive SparkIV doesn't change (only GTA IV's and the episodes' archives can be changed).");
      }

      var files = new List<(string path, File target)>();
      var missing = new List<string>();
      foreach (var argument in arguments.Positional.Skip(1))
      {
        string path = Path.GetFullPath(argument);
        if (!System.IO.File.Exists(path))
        {
          throw new CliException("Not found: " + argument);
        }
        // Only replacing is supported: the file must already be there with the same name.
        if (directory.FindByName(Path.GetFileName(path)) is File existing)
        {
          files.Add((path, existing));
        }
        else
        {
          missing.Add(Path.GetFileName(path));
        }
      }
      if (missing.Count > 0)
      {
        throw new CliException("Not in " + target.Path + " (only files with the same name can be replaced): " + string.Join(", ", missing));
      }
      if (!yes)
      {
        foreach (var (path, existing) in files)
        {
          Console.Out.WriteLine("would replace " + target.Path + "\\" + existing.Name + " with " + path);
        }
        Console.Error.WriteLine("Nothing written. Add --yes to replace them and save " + Saving.Chain(target.Volume).Last().Name + " (the originals are kept in " + Backups.Folder + ").");
        return Error;
      }
      foreach (var (path, existing) in files)
      {
        existing.SetData(System.IO.File.ReadAllBytes(path));
      }
      SaveVolume(target.Volume, session);
      Progress(Count(files.Count, "file", "files") + " replaced in " + target.Path + ".");
      return Ok;
    }

    private static int ReplaceTexture(Arguments arguments, CliSession session)
    {
      bool yes = arguments.Flag("yes");
      if (arguments.Positional.Count != 3)
      {
        throw new CliException("Give the file, the texture and the picture: SparkIV replace-texture <file> <texture> <picture> --yes");
      }
      var entries = session.Resolve(arguments.Positional[0]);
      if (entries.Count != 1 || entries[0].File is not File file)
      {
        throw new CliException(arguments.Positional[0] + " is not one file.");
      }
      string picture = Path.GetFullPath(arguments.Positional[2]);
      if (!System.IO.File.Exists(picture))
      {
        throw new CliException("Not found: " + arguments.Positional[2]);
      }
      if (Volumes.IsReadOnly(entries[0].Volume))
      {
        throw new CliException(entries[0].Path + " is in an archive SparkIV doesn't change (only GTA IV's and the episodes' archives can be changed).");
      }
      string extension = Path.GetExtension(file.Name).ToLowerInvariant();
      IViewer viewer = extension switch
      {
        ".wtd" => new TextureViewer(),
        ".wdr" or ".wdd" or ".wft" => new ModelTextureViewer(),
        ".whm" => new WebPageTextureViewer(),
        _ => throw new CliException(file.Name + " has no textures SparkIV can replace (.wtd, .wdr, .wdd, .wft, .whm)."),
      };
      byte[] original = file.GetData();
      using var dictionary = (TextureDictionary)viewer.Load(file, original);
      if (!dictionary.CanReplace)
      {
        throw new CliException("The textures of " + file.Name + " can't be replaced.");
      }
      string wanted = arguments.Positional[1];
      var texture = dictionary.Textures.FirstOrDefault(t => t.Title.Equals(wanted, StringComparison.OrdinalIgnoreCase))
        ?? throw new CliException(file.Name + " has no texture " + wanted + "; it has: " + string.Join(", ", dictionary.Textures.Select(t => t.Title)));
      if (!yes)
      {
        Console.Out.WriteLine("would replace " + texture.Title + " (" + texture.Width + " x " + texture.Height + ", " + texture.FormatName + ") in " + entries[0].Path + " with " + picture);
        Console.Error.WriteLine("Nothing written. Add --yes to replace it and save (the original is kept in " + Backups.Folder + ").");
        return Error;
      }
      dictionary.Replace(texture, picture);
      file.SetData(dictionary.Save(original));
      SaveVolume(entries[0].Volume, session);
      Progress(texture.Title + " in " + entries[0].Path + " is now " + Path.GetFileName(picture) + " (" + texture.Width + " x " + texture.Height + ", " + texture.FormatName + ").");
      return Ok;
    }

    /// <summary>Save in the window: the archive (and those around it) written, the originals kept first.</summary>
    private static void SaveVolume(Volume volume, CliSession session)
    {
      var saved = new List<Volume>();
      var targets = Saving.Targets(volume);
      try
      {
        Saving.Save(volume, session.Volumes, saved);
      }
      catch (OperationCanceledException ex)
      {
        throw new CliException("Not saved: " + ex.Message);
      }
      Progress("Wrote " + string.Join(", ", targets) + ". The originals are kept in " + Backups.Folder + ".");
    }

    #endregion

    #region games

    /// <summary>
    /// Not listed: the save editor starts SparkIV with it to compute a GTA VI save's authentication code in a process
    /// of its own, since that runs the game's code ("gtavi-save-mac &lt;executable&gt; &lt;file&gt;": the code over
    /// the whole file, as hex on standard output).
    /// </summary>
    internal const string SaveMacCommandName = "gtavi-save-mac";

    private static int SaveMacCommand(string[] args)
    {
      if (args.Length != 2)
      {
        Console.Error.WriteLine("Usage: SparkIV " + SaveMacCommandName + " <game_scarlett_master.exe> <file>");
        return Error;
      }
      try
      {
        var exe = RageLib.GtaVI.Save.SaveExecutable.Open(System.IO.File.ReadAllBytes(args[0]));
        byte[] data = System.IO.File.ReadAllBytes(args[1]);
        Console.Out.WriteLine(Convert.ToHexString(RageLib.GtaVI.Save.SaveMac.Compute(exe, data)));
        return Ok;
      }
      catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
      {
        Console.Error.WriteLine(ex.Message);
        return Error;
      }
    }

    private static int GamesCommand(Arguments arguments, CliSession session)
    {
      var output = Console.Out;
      foreach (var game in Games.All)
      {
        foreach (var platform in game.Platforms)
        {
          string? folder = Games.InstallFolder(game, platform);
          output.WriteLine((game.Name + (game.Platforms.Count > 1 ? " (" + platform + ")" : "")).PadRight(46) + (folder ?? "-"));
        }
      }
      return Ok;
    }

    #endregion
  }
}
