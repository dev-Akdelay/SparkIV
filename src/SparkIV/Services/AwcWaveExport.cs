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
using System.Threading;
using RageLib.Audio.Playback;
using RageLib.GtaVI.Audio;

namespace SparkIV.WinUI.Services
{
  /// <summary>
  /// Converts audio wave containers (.awc of GTA VI and RDR2) to WAV files: every track of a bank, and every bank
  /// of a folder or archive, each bank in a folder of its own. Music is written while it is decoded, a piece at a
  /// time, so an hour-long track needs no more memory than a short one.
  /// </summary>
  internal static class AwcWaveExport
  {
    /// <summary>What an export wrote and what it could not.</summary>
    public sealed class Result
    {
      public int Banks;
      public int Tracks;
      /// <summary>Tracks that can't be converted yet (more than two channels, codecs not supported).</summary>
      public int Skipped;
      public int Failed;
      public readonly List<string> Errors = new List<string>();

      /// <summary>The bank being converted (for a progress line).</summary>
      public volatile string Current = "";

      public void AddError(string message)
      {
        lock (Errors)
        {
          if (Errors.Count < 20) Errors.Add(message);
        }
      }
    }

    /// <summary>Whether the data is an audio wave container ("ADAT").</summary>
    public static bool IsAwc(byte[] data) =>
      data.Length >= 4 && data[0] == 'A' && data[1] == 'D' && data[2] == 'A' && data[3] == 'T';

    /// <summary>
    /// Writes every track of a bank into <paramref name="folder"/> as "&lt;track name&gt;.wav" (the name the viewer
    /// shows, or the track's id). The multichannel source of a music bank is left out: its channels are the tracks.
    /// </summary>
    public static void ExportBank(AwcFile awc, byte[] data, string folder, Result result, CancellationToken cancel = default)
    {
      Directory.CreateDirectory(folder);
      var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      foreach (var stream in awc.Streams)
      {
        cancel.ThrowIfCancellationRequested();
        if (stream.IsMultichannelSource)
        {
          continue;
        }
        if (!stream.IsDecodable)
        {
          result.Skipped++;
          continue;
        }

        string name = SafeFileName(stream.Name);
        string unique = name;
        for (int i = 2; !used.Add(unique); i++)
        {
          unique = name + " (" + i + ")";
        }
        string path = Path.Combine(folder, unique + ".wav");
        try
        {
          using (var output = new FileStream(path, FileMode.Create, FileAccess.Write))
          {
            WriteTrack(stream, data, output);
          }
          result.Tracks++;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
          result.Failed++;
          result.AddError(path + ": " + ex.Message);
          try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
      }
      result.Banks++;
    }

    /// <summary>One track as a WAV file: music decoded while it is written, other sounds decoded whole.</summary>
    public static void WriteTrack(AwcStream stream, byte[] data, Stream output)
    {
      var pcm = AwcDecoder.OpenStream(stream, data);
      if (pcm == null)
      {
        var audio = AwcDecoder.Decode(stream, data);
        pcm = new MemoryPcmStream(audio.Pcm, audio.Channels, audio.SampleRate);
      }
      WriteWav(output, pcm);
    }

    /// <summary>16-bit PCM WAV of a stream, written a piece at a time.</summary>
    public static void WriteWav(Stream stream, IPcmStream pcm)
    {
      int channels = pcm.Channels;
      long dataBytes = pcm.Frames * channels * 2;
      if (dataBytes > uint.MaxValue - 36)
      {
        throw new NotSupportedException("The track is too long for a WAV file (more than 4 GB).");
      }
      var w = new BinaryWriter(stream);
      int rate = pcm.SampleRate;
      w.Write(0x46464952);                 // "RIFF"
      w.Write((uint)(36 + dataBytes));
      w.Write(0x45564157);                 // "WAVE"
      w.Write(0x20746D66);                 // "fmt "
      w.Write(16);
      w.Write((short)1);                   // PCM
      w.Write((short)channels);
      w.Write(rate);
      w.Write(rate * channels * 2);        // byte rate
      w.Write((short)(channels * 2));      // block align
      w.Write((short)16);                  // bits per sample
      w.Write(0x61746164);                 // "data"
      w.Write((uint)dataBytes);

      const int Chunk = 65536;
      var samples = new short[Chunk * channels];
      var bytes = new byte[samples.Length * 2];
      pcm.Seek(0);
      int n;
      while ((n = pcm.Read(samples, Chunk)) > 0)
      {
        Buffer.BlockCopy(samples, 0, bytes, 0, n * channels * 2);
        w.Write(bytes, 0, n * channels * 2);
      }
      w.Flush();
    }

    /// <summary>A name that is allowed as a file or folder name.</summary>
    public static string SafeFileName(string name)
    {
      foreach (char c in Path.GetInvalidFileNameChars())
      {
        name = name.Replace(c, '_');
      }
      name = name.Trim().TrimEnd('.');
      return name.Length == 0 ? "_" : name;
    }
  }
}
