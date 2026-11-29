/**********************************************************************\

 RageLib - SparkIV
 How sure a recovered name is.

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

\**********************************************************************/

namespace RageLib.Common
{
  /// <summary>
  /// How sure a name recovered from a hash is. Names are shown without any mark; the UI can mark the ones that are
  /// not <see cref="Sure"/> when the user asks for it (Settings).
  /// </summary>
  public enum NameConfidence
  {
    /// <summary>Confirmed or verified (the full hash matches, or the game data states the name).</summary>
    Sure = 0,
    /// <summary>The hash matches, but the evidence is weaker (short hash, a single brute-forced source).</summary>
    Likely = 1,
    /// <summary>A plausible name with little evidence; may be wrong.</summary>
    Guess = 2,
  }
}
