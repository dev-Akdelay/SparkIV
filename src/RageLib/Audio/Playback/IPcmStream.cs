/**********************************************************************\

 RageLib - SparkIV
 A source of 16-bit interleaved PCM that is read piece by piece, so that
 long tracks (the GTA VI end credits run an hour) are decoded while they
 play instead of all at once before.

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 GNU General Public License for more details.

\**********************************************************************/

using System;

namespace RageLib.Audio.Playback
{
  /// <summary>16-bit interleaved PCM read in pieces, with seeking.</summary>
  public interface IPcmStream
  {
    int Channels { get; }
    int SampleRate { get; }

    /// <summary>The length in frames (one sample per channel).</summary>
    long Frames { get; }

    /// <summary>Continues reading at <paramref name="frame"/> (0 to <see cref="Frames"/>).</summary>
    void Seek(long frame);

    /// <summary>Reads up to <paramref name="frames"/> frames into <paramref name="buffer"/> (interleaved); returns
    /// how many were read, fewer only at the end.</summary>
    int Read(Span<short> buffer, int frames);
  }

  /// <summary>A PCM buffer that is already decoded, read as a stream.</summary>
  public sealed class MemoryPcmStream : IPcmStream
  {
    private readonly short[] _pcm;
    private long _frame;

    public MemoryPcmStream(short[] pcm, int channels, int sampleRate)
    {
      _pcm = pcm ?? Array.Empty<short>();
      Channels = Math.Max(1, channels);
      SampleRate = sampleRate > 0 ? sampleRate : 48000;
      Frames = _pcm.Length / Channels;
    }

    public int Channels { get; }
    public int SampleRate { get; }
    public long Frames { get; }

    public void Seek(long frame) => _frame = Math.Clamp(frame, 0, Frames);

    public int Read(Span<short> buffer, int frames)
    {
      int n = (int)Math.Min(frames, Frames - _frame);
      if (n <= 0) return 0;
      _pcm.AsSpan((int)(_frame * Channels), n * Channels).CopyTo(buffer);
      _frame += n;
      return n;
    }
  }
}
