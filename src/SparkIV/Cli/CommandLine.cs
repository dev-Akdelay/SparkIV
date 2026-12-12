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
using System.Reflection;
using SparkIV.WinUI.Services;

namespace SparkIV.WinUI.Cli
{
  /// <summary>
  /// SparkIV without its window: "SparkIV &lt;command&gt; ...". It opens archives, lists, extracts, exports and imports
  /// with the same code the window uses (the volumes, the keys of the games, the viewers' exports), so what it writes
  /// is what the window would write. See docs/command-line.md.
  /// </summary>
  internal static partial class CommandLine
  {
    /// <summary>Exit codes.</summary>
    private const int Ok = 0, Error = 1, SomeFailed = 2;

    private static readonly string[] HelpWords = { "help", "--help", "-h", "-?", "/?" };
    private static readonly string[] VersionWords = { "version", "--version" };

    /// <summary>The commands, in the order the help lists them.</summary>
    private static readonly Command[] Commands =
    {
      new Command("list", "<path>... [-r] [-l] [--archives]", "Lists the files of a folder or archive.", List,
        "Lists what is in a folder on disk, an archive or a folder in an archive. A path goes on into archives like into\n" +
        "folders, also archives in archives (E:\\GTA IV\\pc\\models\\cdimages\\vehicles.img\\admiral.wft). * and ? match names.\n" +
        "\n" +
        "  -r, --recursive   also what is in the folders in it\n" +
        "  -l, --long        with size, stored size and what each file is\n" +
        "  --archives        with -r: also what is in the archives in it"),
      new Command("info", "<path>...", "Shows what SparkIV knows about a file.", Info,
        "Shows a file's size, how it is stored, what kind of file it is and the forms \"export\" can write it in."),
      new Command("extract", "<path>... -o <folder> [--archives]", "Writes files as they are stored (Export).", Extract,
        "Writes files as they are stored in the archive, as \"Export\" in the window does: a folder with everything in\n" +
        "it, an archive's or folder's top with everything in it.\n" +
        "\n" +
        "  -o, --out <folder>   where to write (made if it isn't there)\n" +
        "  --archives           also unpack the archives in it, each into a folder of its name"),
      new Command("export", "<path>... -o <folder> [--as <form>] [--raw] [--archives]", "Writes files in a readable form (the viewers' exports).", Export,
        "Writes files as the viewers export them: textures as PNG, audio as WAV, models as OBJ, scripts and metadata as\n" +
        "text. A folder or archive is exported with everything in it, its folders kept. \"info\" lists the forms of a\n" +
        "file; the first one is used unless --as names another.\n" +
        "\n" +
        "  -o, --out <folder>   where to write (made if it isn't there)\n" +
        "  --as <form>          the form to write (\"decompiled\", \"types\", \"png\", \"obj\" ...); \"all\": every form.\n" +
        "                       Files that have no such form are left out.\n" +
        "  --raw                files without a readable form are written as they are stored, not left out\n" +
        "  --archives           also export what is in the archives in it"),
      new Command("show", "<path> [--as <form>]", "Writes a file's text to the console.", Show,
        "Writes a text form of one file (a script decompiled, metadata as XML, a text table ...) to standard output.\n" +
        "\n" +
        "  --as <form>   the form (see \"info\"); else the first text form"),
      new Command("wav", "<path>... -o <folder>", "Writes the audio banks (.awc) as WAV (Export as WAV).", Wav,
        "Converts the audio banks (.awc) of GTA VI and RDR2 to WAV files, as \"Export as WAV\" in the window does: each\n" +
        "bank becomes a folder with one WAV per track; folders and archives (also archives in archives, up to four deep)\n" +
        "are searched through and keep their structure.\n" +
        "\n" +
        "  -o, --out <folder>   where to write (made if it isn't there)"),
      new Command("import", "<folder> <file>... --yes", "Replaces files in an archive and saves it (Import, Save).", Import,
        "Replaces files of a folder in an archive (or on disk) with files of the same name, then saves the archive, as\n" +
        "Import and Save in the window do: an archive in an archive goes into the one around it, up to the file on\n" +
        "disk; before a file is replaced the first time, its original is kept in the backup folder (Settings). Only\n" +
        "GTA IV's and the episodes' archives can be changed.\n" +
        "\n" +
        "  --yes   write the game files (without it, only what would be replaced is listed)"),
      new Command("replace-texture", "<file> <texture> <picture> --yes", "Replaces a texture with a picture and saves.", ReplaceTexture,
        "Replaces a texture of a texture dictionary (.wtd), a model with textures or a web page with a picture (PNG,\n" +
        "JPEG, BMP ...), as \"Replace\" in the texture viewer does: scaled to the texture's size and encoded in its\n" +
        "format, its mipmap levels made again. Then the file is saved as \"import\" does. GTA IV's textures only.\n" +
        "\n" +
        "  --yes   write the game files (without it, nothing is changed)"),
      new Command("games", "", "Lists the games SparkIV knows and where they are installed.", GamesCommand,
        "Lists the games and platforms SparkIV reads, with the folder each is installed in (as set in Settings, or\n" +
        "found)."),
    };

    private const string CommonOptions =
      "Options of every command:\n" +
      "  --game <folder>   the game whose keys open archives that don't lie in its folder\n" +
      "  --exe <file>      the GTA VI executable (game_scarlett_master.exe, or eboot.bin of the PlayStation 5),\n" +
      "                    for archives and scripts that don't lie next to it (else: RPF9_EXE)\n" +
      "  -q, --quiet       no progress lines, only warnings and errors";

    private sealed class Command
    {
      public Command(string name, string usage, string summary, Func<Arguments, CliSession, int> run, string help)
      {
        Name = name;
        Usage = usage;
        Summary = summary;
        Run = run;
        Help = help;
      }

      public string Name { get; }
      public string Usage { get; }
      public string Summary { get; }
      public Func<Arguments, CliSession, int> Run { get; }
      public string Help { get; }
    }

    private static bool s_quiet;

    /// <summary>Whether SparkIV was started with a command (else it opens its window, also with a file to open).</summary>
    public static bool IsCommand(string[] args)
    {
      if (args.Length == 0)
      {
        return false;
      }
      string first = args[0].ToLowerInvariant();
      return HelpWords.Contains(first) || VersionWords.Contains(first) || Commands.Any(c => c.Name == first) || first == SaveMacCommandName || IsMistypedCommand(args[0]);
    }

    /// <summary>
    /// A word that is no command and no file ("SparkIV exprot ..."): told so, rather than the window opening. A file
    /// SparkIV is started with has a path (Explorer gives the full one) or an extension.
    /// </summary>
    private static bool IsMistypedCommand(string first) =>
      System.Text.RegularExpressions.Regex.IsMatch(first, "^[A-Za-z][A-Za-z0-9-]*$") && !System.IO.File.Exists(first) && !System.IO.Directory.Exists(first);

    /// <summary>Runs the command; returns the exit code.</summary>
    public static int Run(string[] args)
    {
      CliConsole.UseUnicode();
      string first = args[0].ToLowerInvariant();
      if (HelpWords.Contains(first))
      {
        return HelpCommand(args.Skip(1).FirstOrDefault());
      }
      if (VersionWords.Contains(first))
      {
        Console.Out.WriteLine("SparkIV " + Version);
        return Ok;
      }
      if (first == SaveMacCommandName)
      {
        return SaveMacCommand(args.Skip(1).ToArray());
      }

      var command = Commands.FirstOrDefault(c => c.Name == first);
      if (command == null)
      {
        Console.Error.WriteLine("Unknown command: " + args[0] + ". \"SparkIV help\" lists the commands; without a command SparkIV opens its window.");
        return Error;
      }
      Arguments arguments;
      try
      {
        arguments = Arguments.Parse(args.Skip(1));
      }
      catch (CliException ex)
      {
        Console.Error.WriteLine(ex.Message);
        Console.Error.WriteLine("Usage: SparkIV " + command.Name + " " + command.Usage + "   (SparkIV help " + command.Name + ")");
        return Error;
      }
      if (arguments.Flag("help", "h"))
      {
        return HelpCommand(command.Name);
      }
      s_quiet = arguments.Flag("quiet", "q");

      try
      {
        if (arguments.Value("exe") is string exe)
        {
          if (!System.IO.File.Exists(exe))
          {
            throw new CliException("Not found: " + exe);
          }
          // The GTA VI readers (archives, scripts) take the executable from here when it isn't next to the archive.
          Environment.SetEnvironmentVariable("RPF9_EXE", Path.GetFullPath(exe));
        }
        GameInstall? game = null;
        if (arguments.Value("game") is string folder)
        {
          game = GameOf(folder);
        }
        using var session = new CliSession(game);
        int code = command.Run(arguments, session);
        arguments.CheckAllUsed();
        return code;
      }
      catch (CliException ex)
      {
        Console.Error.WriteLine(ex.Message);
        return Error;
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
      {
        // A file that can't be read or written: what is wrong is in the message.
        Fail("Error", ex);
        return Error;
      }
      catch (Exception ex)
      {
        Console.Error.WriteLine("Error: " + ex.Message);
        Console.Error.WriteLine(ex.GetType().FullName + (ex.StackTrace != null ? Environment.NewLine + ex.StackTrace : ""));
        return Error;
      }
    }

    private static string Version =>
      typeof(CommandLine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
      ?? typeof(CommandLine).Assembly.GetName().Version?.ToString() ?? "";

    private static int HelpCommand(string? name)
    {
      if (name != null && Commands.FirstOrDefault(c => c.Name == name.ToLowerInvariant()) is Command command)
      {
        Console.Out.WriteLine("SparkIV " + command.Name + " " + command.Usage);
        Console.Out.WriteLine();
        Console.Out.WriteLine(command.Help);
        Console.Out.WriteLine();
        Console.Out.WriteLine(CommonOptions);
        return Ok;
      }
      if (name != null)
      {
        Console.Error.WriteLine("Unknown command: " + name);
      }
      Console.Out.WriteLine("SparkIV " + Version + " - the command line. Without a command SparkIV opens its window.");
      Console.Out.WriteLine();
      Console.Out.WriteLine("Usage: SparkIV <command> [arguments]");
      Console.Out.WriteLine();
      Console.Out.WriteLine("Commands:");
      int width = Commands.Max(c => c.Name.Length) + 2;
      foreach (var c in Commands)
      {
        Console.Out.WriteLine("  " + c.Name.PadRight(width) + c.Summary);
      }
      Console.Out.WriteLine("  " + "help".PadRight(width) + "This help, or with a command its own (SparkIV help export).");
      Console.Out.WriteLine("  " + "version".PadRight(width) + "SparkIV's version.");
      Console.Out.WriteLine();
      Console.Out.WriteLine("A path goes on into archives like into folders, also archives in archives:");
      Console.Out.WriteLine("  SparkIV list \"E:\\GTA VI\\update.rpf\\x64\"");
      Console.Out.WriteLine("  SparkIV export \"E:\\GTA VI\\script.rpf\\*.zscript\" -o scripts --as decompiled");
      Console.Out.WriteLine();
      Console.Out.WriteLine(CommonOptions);
      Console.Out.WriteLine();
      Console.Out.WriteLine("Exit codes: 0 done, 1 error (nothing or not everything done), 2 done, but some files failed.");
      return name == null ? Ok : Error;
    }

    /// <summary>The game in a folder given with --game.</summary>
    private static GameInstall GameOf(string folder)
    {
      string full = Path.GetFullPath(folder);
      foreach (var game in Games.All)
      {
        if (!game.IsInstall(full))
        {
          continue;
        }
        string platform = game.Platforms[0];
        if (game == Games.GtaVI && RageLib.FileSystem.GtaVIFileSystem.GameExecutable(full) is string exe &&
            Path.GetFileName(exe).Equals(RageLib.FileSystem.GtaVIFileSystem.Ps5ExecutableName, StringComparison.OrdinalIgnoreCase))
        {
          platform = Games.PlayStation5;
        }
        if (game == Games.GtaVI && Environment.GetEnvironmentVariable("RPF9_EXE") is not { Length: > 0 })
        {
          Environment.SetEnvironmentVariable("RPF9_EXE", RageLib.FileSystem.GtaVIFileSystem.GameExecutable(full));
        }
        // The Complete Edition: GTA IV's folder is also the episodes'.
        return new GameInstall(game, full, platform);
      }
      throw new CliException(full + " is not the folder of a game SparkIV knows (" + string.Join(", ", Games.All.Select(g => g.Name)) + ").");
    }

    /// <summary>A progress line (standard error, so standard output stays the data); none with --quiet.</summary>
    internal static void Progress(string line)
    {
      if (!s_quiet)
      {
        Console.Error.WriteLine(line);
      }
    }

    internal static void Warn(string line) => Console.Error.WriteLine("Warning: " + line);

    internal static void Fail(string what, Exception ex) =>
      Console.Error.WriteLine(what + ": " + ex.Message +
        // The viewers ask for a GTA VI archive to be opened first; here the executable can also be given.
        (ex is FileNotFoundException && ex.Message.Contains(RageLib.FileSystem.GtaVIFileSystem.ExecutableName, StringComparison.Ordinal)
          ? " Or give it with --exe <file>." : ""));

    internal static string Count(int n, string one, string many) =>
      n.ToString("N0", CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many);

    private static string OutputFolder(Arguments arguments)
    {
      string folder = arguments.Value("out", "o") ?? throw new CliException("Where to write is missing: -o <folder>.");
      folder = Path.GetFullPath(folder);
      System.IO.Directory.CreateDirectory(folder);
      return folder;
    }

    /// <summary>
    /// Where what is in an archive's or folder's top goes: into <paramref name="folder"/> itself when it is the only
    /// thing written, else into a folder of its name, so several archives don't mix.
    /// </summary>
    private static string TopFolder(CliEntry entry, string folder, int count)
    {
      if (count == 1)
      {
        return folder;
      }
      string path = Path.Combine(folder, Viewers.ViewerExport.SafeFileName(entry.Name));
      System.IO.Directory.CreateDirectory(path);
      return path;
    }

    /// <summary>Everything the path arguments stand for; at least one path.</summary>
    private static List<CliEntry> Entries(Arguments arguments, CliSession session, int skip = 0)
    {
      var paths = arguments.Positional.Skip(skip).ToList();
      if (paths.Count == 0)
      {
        throw new CliException("A path is missing.");
      }
      return paths.SelectMany(session.Resolve).ToList();
    }
  }
}
