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

using Microsoft.UI.Xaml;
using RageLib.Common;
using Windows.UI.Text;

namespace SparkIV.WinUI.Services
{
  /// <summary>
  /// How names recovered from hashes that are not confirmed are marked, when the user asks for it (Settings → Names):
  /// likely names in yellow (brush UncertainNameBrush in App.xaml), guessed names in yellow italics. Every view that
  /// marks names shows <see cref="Legend"/> next to them. Views read the setting when they open.
  /// </summary>
  internal static class NameMarks
  {
    public static bool On => AppSettings.MarkUncertainNames;

    public static bool IsMarked(NameConfidence confidence) => confidence != NameConfidence.Sure && On;

    public static Visibility PlainVisibility(NameConfidence confidence) => IsMarked(confidence) ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility MarkedVisibility(NameConfidence confidence) => IsMarked(confidence) ? Visibility.Visible : Visibility.Collapsed;

    public static FontStyle Style(NameConfidence confidence) => confidence == NameConfidence.Guess ? FontStyle.Italic : FontStyle.Normal;

    /// <summary>The tooltip of a marked name.</summary>
    public static string Hint(NameConfidence confidence) => confidence switch
    {
      NameConfidence.Guess => "Guessed name: plausible, but with little evidence – it may be wrong.",
      NameConfidence.Likely => "Likely name: its hash matches, but the evidence is weaker than for a confirmed name (a short hash, or only a list with many brute-forced names has it).",
      _ => "",
    };

    /// <summary>What yellow means, shown where marked names appear.</summary>
    public const string Legend = "Yellow names are not confirmed: yellow = likely, yellow italic = guessed. (Settings → Names)";
  }
}
