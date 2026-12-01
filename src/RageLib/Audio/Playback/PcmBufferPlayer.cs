/**********************************************************************\

 RageLib - SparkIV
 Plays 16-bit interleaved PCM through the Windows waveOut device, with the
 same transport as AudioPlayer (play/pause/stop, seek, position, length,
 volume, loop). The PCM comes from an IPcmStream that is read while it
 plays (a decoded buffer, or a decoder that works ahead of the device by
 a few device buffers), so long tracks start at once.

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
using System.Runtime.InteropServices;

namespace RageLib.Audio.Playback
{
  /// <summary>Plays 16-bit PCM (1 or 2 channels) from a buffer or a stream that is decoded while it plays.</summary>
  public sealed class PcmBufferPlayer : IDisposable
  {
    private const int FramesPerBuffer = 4096;
    private const int BufferCount = 3;

    private IPcmStream _source;
    private int _channels = 1;
    private int _rate;
    private long _totalFrames;

    private WaveFormat _format;
    private WaveOutPlayer _player;
    private short[] _samples;     // scratch for one device buffer

    private long _startFrame;     // base for the device position after a (re)open
    private long _fillFrame;      // where the Filler reads in the track (0 .. total)
    private int _fadeFrames;      // length of the end fade-out, in frames
    private bool _paused;
    private volatile bool _looped;
    private volatile float _volume = 1.0f;

    /// <summary>Loads a decoded buffer to play. Stops any current playback.</summary>
    public void Load(short[] pcm, int channels, int sampleRate) => Load(new MemoryPcmStream(pcm, channels, sampleRate));

    /// <summary>Loads a stream to play; it is read while it plays. Stops any current playback.</summary>
    public void Load(IPcmStream source)
    {
      Stop();
      _source = source ?? new MemoryPcmStream(null, 1, 48000);
      _channels = Math.Max(1, _source.Channels);
      _rate = _source.SampleRate > 0 ? _source.SampleRate : 48000;
      _totalFrames = Math.Max(0, _source.Frames);
      _format = new WaveFormat(_rate, 16, _channels);
      _samples = new short[FramesPerBuffer * _channels];
      _startFrame = 0;
      // ~8 ms end fade-out, so a track that ends on a loud sample (a music loop point)
      // does not click when playback stops. Never longer than half the track.
      _fadeFrames = (int)Math.Clamp(_rate / 125, 1, Math.Max(1, _totalFrames / 2));
    }

    public bool HasAudio => _source != null && _totalFrames > 0;

    public bool Looped
    {
      get { return _looped; }
      set { _looped = value; }
    }

    /// <summary>Output volume from 0 to 1.</summary>
    public float Volume
    {
      get { return _volume; }
      set { _volume = Math.Max(0f, Math.Min(1f, value)); }
    }

    public bool IsPlaying => _player != null && !_paused;
    public bool IsPaused => _player != null && _paused;

    public TimeSpan Length => TimeSpan.FromSeconds(_rate > 0 ? (double)_totalFrames / _rate : 0);

    private long RawPositionFrames => _startFrame + (_player == null ? 0 : _player.GetPlayedFrames());

    private long PositionFrames
    {
      get
      {
        if (_totalFrames == 0) return 0;
        long position = RawPositionFrames;
        return _looped ? position % _totalFrames : Math.Min(position, _totalFrames);
      }
    }

    public TimeSpan Position => TimeSpan.FromSeconds(_rate > 0 ? (double)PositionFrames / _rate : 0);

    /// <summary>True once a non-looped track has been played to the end.</summary>
    public bool HasEnded => _player != null && !_looped && RawPositionFrames >= _totalFrames;

    private void Filler(IntPtr data, int size)
    {
      int frames = size / (2 * _channels);
      float volume = _volume;
      long total = _totalFrames;
      var samples = _samples.AsSpan(0, frames * _channels);

      // Read from the source; at its end start again from the beginning when looping, else silence.
      int got = 0;
      while (got < frames)
      {
        int n = total > 0 ? _source.Read(samples.Slice(got * _channels), frames - got) : 0;
        if (n > 0)
        {
          ApplyGain(samples.Slice(got * _channels, n * _channels), _fillFrame, total, volume);
          got += n;
          _fillFrame += n;
          continue;
        }
        if (_looped && total > 0 && _fillFrame > 0)
        {
          _source.Seek(0);
          _fillFrame = 0;
          continue;
        }
        samples.Slice(got * _channels).Clear();
        break;
      }

      Marshal.Copy(_samples, 0, data, frames * _channels);
    }

    // The volume, and when not looping a fade of the last few milliseconds to zero (looping joins the end to the start).
    private void ApplyGain(Span<short> s, long firstFrame, long total, float volume)
    {
      int frames = s.Length / _channels;
      bool fade = !_looped && total - (firstFrame + frames) < _fadeFrames;
      if (volume == 1f && !fade) return;
      for (int f = 0; f < frames; f++)
      {
        float gain = volume;
        if (fade)
        {
          long remain = total - (firstFrame + f);
          if (remain < _fadeFrames) gain *= (float)Math.Max(0, remain) / _fadeFrames;
        }
        for (int c = 0; c < _channels; c++)
        {
          int i = f * _channels + c;
          s[i] = (short)(s[i] * gain);
        }
      }
    }

    public void Play()
    {
      if (!HasAudio) return;

      if (IsPaused)
      {
        _player.Resume();
        _paused = false;
        return;
      }
      if (IsPlaying) return;

      if (_startFrame >= _totalFrames) _startFrame = 0;
      _fillFrame = _startFrame;
      _source.Seek(_startFrame);
      _paused = false;
      _player = new WaveOutPlayer(-1, _format, FramesPerBuffer * _format.nBlockAlign, BufferCount, Filler);
    }

    public void Pause()
    {
      if (IsPlaying)
      {
        _player.Pause();
        _paused = true;
      }
    }

    public void Seek(TimeSpan position)
    {
      if (!HasAudio) return;
      bool wasPlaying = IsPlaying;
      CloseDevice();
      _startFrame = Math.Max(0, Math.Min(_totalFrames, (long)(position.TotalSeconds * _rate)));
      if (wasPlaying) Play();
    }

    public void Stop()
    {
      CloseDevice();
      _startFrame = 0;
    }

    private void CloseDevice()
    {
      if (_player != null)
      {
        _startFrame = PositionFrames; // keep where it was, for a following Seek/Play
        _player.Dispose();
        _player = null;
      }
      _paused = false;
    }

    public void Dispose() => Stop();
  }
}
