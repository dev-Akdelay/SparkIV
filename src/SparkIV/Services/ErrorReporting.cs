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
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace SparkIV.WinUI.Services
{
  /// <summary>
  /// A window that can tell the user about an error nobody caught (in its message bar).
  /// </summary>
  internal interface IShowsErrors
  {
    /// <summary>Shows the error; false if the window can't (it is closed).</summary>
    bool ShowUnexpectedError(string title, string message);
  }

  /// <summary>
  /// Errors nobody caught: written to the error log with their stack trace, and shown in the window the user
  /// last worked in, so SparkIV doesn't just vanish. When no window can show it, the error ends SparkIV as
  /// before (it is in the log then).
  /// </summary>
  internal static class ErrorReporting
  {
    private static readonly List<Window> s_windows = new();
    private static Window? s_active;

    /// <summary>Hooks the handlers up; once, when the app starts.</summary>
    public static void Install(Application app)
    {
      app.UnhandledException += OnUnhandledException;
      // Not on the UI thread: SparkIV ends anyway, but the log says why.
      AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
        ErrorLog.Write("Unhandled error (background thread)", e.ExceptionObject as Exception);
      TaskScheduler.UnobservedTaskException += (sender, e) =>
      {
        ErrorLog.Write("Unobserved task error", e.Exception);
        e.SetObserved();
      };
    }

    /// <summary>A window that can show errors (<see cref="IShowsErrors"/>): remembered while it is open.</summary>
    public static void Track(Window window)
    {
      s_windows.Add(window);
      s_active ??= window;
      window.Activated += (sender, args) =>
      {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
          s_active = window;
        }
      };
      window.Closed += (sender, args) =>
      {
        s_windows.Remove(window);
        if (s_active == window)
        {
          s_active = s_windows.Count > 0 ? s_windows[^1] : null;
        }
      };
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
      Exception? exception = e.Exception;
      ErrorLog.Write("Unhandled error", exception);

      string message = (exception?.Message ?? e.Message) +
                       "\nSparkIV kept running. If something looks wrong now, restart it before saving anything." +
                       "\nDetails: " + ErrorLog.FilePath;
      // The window the user worked in last, else any other one that is still open.
      var candidates = new List<Window>();
      if (s_active != null)
      {
        candidates.Add(s_active);
      }
      for (int i = s_windows.Count - 1; i >= 0; i--)
      {
        if (s_windows[i] != s_active)
        {
          candidates.Add(s_windows[i]);
        }
      }
      foreach (var window in candidates)
      {
        try
        {
          if (window is IShowsErrors target && target.ShowUnexpectedError("Something went wrong", message))
          {
            e.Handled = true;
            return;
          }
        }
        catch (Exception)
        {
          // That window can't show it: try the next one.
        }
      }
      // No window to say it in: SparkIV ends, as it did without this handler; the log has the details.
    }
  }

  /// <summary>
  /// The error log: %LOCALAPPDATA%\SparkIV\errors.log, the full error with its stack trace for bug reports.
  /// Kept small: past 1 MB it becomes errors.old.log and a new one is started.
  /// </summary>
  internal static class ErrorLog
  {
    private static readonly object s_lock = new();

    public static readonly string FilePath =
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkIV", "errors.log");

    /// <summary>Appends an error; never throws (a log that fails must not cause another error).</summary>
    public static void Write(string where, Exception? exception)
    {
      try
      {
        string version = typeof(ErrorLog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        string entry = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  SparkIV " + version + "  " + where + Environment.NewLine +
                       (exception?.ToString() ?? "(no details)") + Environment.NewLine + Environment.NewLine;
        lock (s_lock)
        {
          Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
          var info = new FileInfo(FilePath);
          if (info.Exists && info.Length > 1024 * 1024)
          {
            System.IO.File.Move(FilePath, Path.ChangeExtension(FilePath, ".old.log"), overwrite: true);
          }
          System.IO.File.AppendAllText(FilePath, entry);
        }
      }
      catch (Exception)
      {
        // Nothing more to do.
      }
    }
  }
}
