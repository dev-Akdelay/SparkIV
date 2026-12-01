/**********************************************************************\

 RageLib - SparkIV
 GTA VI (RPF9) audio wave container decoder: turns an AWC stream's stored
 codec data into 16-bit interleaved PCM for playback and WAV export.

 GTA VI AWC audio is Opus (codec 0x0B) at 48 kHz, or occasionally raw PCM16; a few streams (vehicle
 engines and other loops) are XMA2 (codec 5, Xbox; XmaDecoder) or MP3 (codec 7, PS5; Mp3Decoder), and
 some Xbox streams are 32-bit float PCM (codec 2).
 The Opus framing was taken from rpf9-explorer's native OpusPreview.cpp and
 verified against real members:

   * The audio data is a run of 2048-byte blocks. Inside a block, each Opus
     packet is stored as a little-endian u16 byte-length followed by the packet
     bytes; a zero length ends the block (the rest is zero padding). A packet
     never straddles a 2048-byte block boundary.
   * An independent stream (its own 0x76 format chunk + 0x55 data chunk) is one
     such run - the whole data chunk.
   * A streamed "music" channel (from a 0x48 multichannel chunk) is interleaved:
     each big block begins with a per-channel table (24 bytes each) giving that
     channel's sub-block count and a repeat-skip (samples of leading packets to
     drop, used for seamless looping); the channel's 2048-byte sub-blocks follow
     a 2048-aligned header and are concatenated across blocks.

 A single Opus decoder instance is fed every packet in order (its state carries
 across blocks); skipped packets are dropped without decoding, as the reference
 does. PCM streams are copied straight through.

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
using System.Buffers.Binary;
using System.Collections.Generic;
using Concentus;
using Concentus.Structs;
using RageLib.Audio.Playback;

namespace RageLib.GtaVI.Audio
{
  /// <summary>Decoded 16-bit interleaved PCM plus the format it plays at.</summary>
  public sealed class AwcDecodedAudio
  {
    public AwcDecodedAudio(short[] pcm, int channels, int sampleRate)
    {
      Pcm = pcm;
      Channels = channels;
      SampleRate = sampleRate;
    }
    public short[] Pcm { get; }
    public int Channels { get; }
    public int SampleRate { get; }
    public long FrameCount => Channels > 0 ? Pcm.Length / Channels : 0;
  }

  public static class AwcDecoder
  {
    private const int OpusRate = 48000;
    private const int MaxFrameSamples = 5760; // 120 ms at 48 kHz, the largest Opus frame

    // Opus carries encoder delay ("pre-skip") at the very start of the decoded signal, and
    // pads the final frame. Dropping ~2.5 ms of pre-skip and any trailing digital-silence pad
    // leaves the real content (the AWC stores no explicit pre-skip, so a safe fixed value is used).
    private const int OpusPreSkip = 120;        // 2.5 ms at 48 kHz
    private const int SilenceThreshold = 6;     // |sample| at or below this is treated as padding silence

    /// <summary>Whether this stream can be decoded to PCM here (Opus or PCM16, 1-2 channels).</summary>
    public static bool CanDecode(AwcStream s) => s != null && s.IsDecodable;

    private readonly struct Span
    {
      public Span(long offset, long size, int skipSamples) { Offset = offset; Size = size; SkipSamples = skipSamples; }
      public long Offset { get; }
      public long Size { get; }
      public int SkipSamples { get; }
    }

    /// <summary>Decodes a stream to interleaved 16-bit PCM. <paramref name="maxSeconds"/> &gt; 0 caps the length.</summary>
    public static AwcDecodedAudio Decode(AwcStream stream, byte[] data, int maxSeconds = 0)
    {
      if (stream == null) throw new ArgumentNullException(nameof(stream));
      if (data == null) throw new ArgumentNullException(nameof(data));
      if (stream.IsMultichannelSource)
        throw new NotSupportedException("The multichannel source row has no single decodable stream; play its channels.");
      int channels = stream.Channels <= 0 ? 1 : stream.Channels;
      if (channels > 2)
        throw new NotSupportedException($"{channels}-channel streams are not supported for playback.");

      var spans = BuildSpans(stream, data);

      return stream.Codec switch
      {
        AwcCodec.Pcm => DecodePcm(spans, data, channels, stream.SampleRate, maxSeconds),
        AwcCodec.Float => DecodeFloat(spans, data, channels, stream.SampleRate, maxSeconds),
        AwcCodec.Mp3 => DecodeMp3(stream, spans, data, channels, maxSeconds),
        AwcCodec.Xma2 => DecodeXma2(stream, spans, data, channels, maxSeconds),
        AwcCodec.Opus when stream.IsStreamed => TrimStreamedOpus(DecodeOpus(spans, data, channels, maxSeconds), stream.Samples),
        AwcCodec.Opus => TrimOpus(DecodeOpus(spans, data, channels, maxSeconds)),
        AwcCodec.Vorbis when stream.VorbisHeaders != null => DecodeVorbis(stream, spans, data, channels, maxSeconds),
        _ => throw new NotSupportedException($"Codec {stream.CodecName} cannot be decoded; export the raw data instead."),
      };
    }

    // Streamed music channels start with 1920 samples (two 20 ms Opus frames) that are not part of the track: the
    // encoder's run-in, made from the track's end so that a loop joins without a seam. Checked on the loading-screen
    // music (audio.rpf\sfx\core.streams.rpf): the decoded packets always hold the header's sample count + 1920, and
    // the 20 ms before sample 1920 equal the track's last 20 ms. Keeping them doubled 37.5 ms at every loop and made
    // every track that much too long. The header's sample count is the exact length (66.000 s, 130.000 s ...).
    // Independent streams (sound effects) do not have this run-in: their sound starts within the first ~10 ms.
    private const int StreamedOpusRunIn = 1920;

    private static AwcDecodedAudio TrimStreamedOpus(AwcDecodedAudio audio, long samples)
    {
      int ch = audio.Channels;
      long frames = audio.FrameCount;
      if (ch <= 0 || frames <= StreamedOpusRunIn) return TrimOpus(audio);
      long len = frames - StreamedOpusRunIn;
      if (samples > 0) len = Math.Min(len, samples);   // the encoder pads the last frame
      var trimmed = new short[len * ch];
      Array.Copy(audio.Pcm, StreamedOpusRunIn * ch, trimmed, 0, (int)(len * ch));
      return new AwcDecodedAudio(trimmed, ch, audio.SampleRate);
    }

    /// <summary>
    /// Whether a streamed Opus music channel is a seamless loop: its run-in (the 1920 samples in front of the track,
    /// see <see cref="StreamedOpusRunIn"/>) repeats the track's end, so that the end joins the start without a seam.
    /// Compares the last 20 ms of the run-in with the last 20 ms of the track. False for silence (a stinger that
    /// fades out has nothing to compare) and for every other kind of stream.
    /// </summary>
    public static bool IsSeamlessLoop(AwcStream stream, byte[] data)
    {
      var pcm = OpenStream(stream, data);
      if (pcm == null || pcm.Frames < 4 * StreamedOpusRunIn) return false;
      const int Window = StreamedOpusRunIn / 2;
      int ch = pcm.Channels;
      var head = DecodeOpus(BuildSpans(stream, data), data, ch, 1).Pcm;
      if (head.Length < StreamedOpusRunIn * ch) return false;
      var tail = new short[Window * ch];
      pcm.Seek(pcm.Frames - Window);
      if (pcm.Read(tail, Window) != Window) return false;
      double signal = 0, diff = 0;
      for (int i = 0; i < Window * ch; i++)
      {
        double a = tail[i], b = head[(StreamedOpusRunIn - Window) * ch + i];
        signal += a * a;
        diff += (a - b) * (a - b);
      }
      double rms = Math.Sqrt(signal / (Window * ch));
      return rms > 64 && Math.Sqrt(diff / (Window * ch)) < 0.1 * rms;
    }

    /// <summary>
    /// The stream as PCM that is decoded while it is read, for streamed Opus music (the end credits run an hour:
    /// decoded whole they took 10 s and 700 MB before the first sound). Null for the streams that are decoded whole
    /// with <see cref="Decode"/> (sound effects, which are short and get their padding trimmed; other codecs).
    /// The PCM is the same as <see cref="Decode"/> gives.
    /// </summary>
    public static IPcmStream OpenStream(AwcStream stream, byte[] data)
    {
      if (stream == null || data == null || stream.Codec != AwcCodec.Opus || !stream.IsStreamed || stream.IsMultichannelSource) return null;
      int channels = stream.Channels <= 0 ? 1 : stream.Channels;
      if (channels > 2) return null;
      var pcm = new OpusPcmStream(BuildSpans(stream, data), data, channels, stream.Samples);
      return pcm.Frames > 0 ? pcm : null;
    }

    /// <summary>Streamed Opus music decoded packet by packet as it is read; jumps start a few packets early.</summary>
    private sealed class OpusPcmStream : IPcmStream
    {
      // After a jump the decoder starts this many packets (20 ms each) before the target: Opus needs about 80 ms of
      // packets to reach the state a decode from the start has, so that the output matches it.
      private const int PreRollPackets = 25;

      private readonly byte[] _data;
      private readonly int[] _offset;
      private readonly int[] _length;
      private readonly long[] _start;   // first sample of each packet in the decoded signal (run-in included)
      private readonly int _count;
      private readonly long _raw;       // samples of all packets
      private readonly short[] _frame;
      private IOpusDecoder _decoder;
      private int _next;                // next packet to decode
      private int _have, _at;           // decoded frames in _frame, and the next one to hand out
      private long _discard;            // decoded frames still to drop (the run-in, the pre-roll of a jump)
      private long _position;           // the frame of the track the next Read starts at

      public OpusPcmStream(List<Span> spans, byte[] data, int channels, long samples)
      {
        _data = data;
        Channels = channels;
        var offset = new List<int>();
        var length = new List<int>();
        var start = new List<long>();
        long raw = 0;
        foreach (var span in spans)
        {
          int skip = span.SkipSamples;
          long end = span.Offset + span.Size;
          for (long blockStart = span.Offset; blockStart < end; blockStart += 2048)
          {
            int blockLen = (int)Math.Min(2048, end - blockStart);
            int p = 0;
            while (p + 2 <= blockLen)
            {
              int bytes = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)blockStart + p));
              if (bytes == 0 || bytes > blockLen - p - 2) break;
              int n = OpusPacketInfo.GetNumSamples(data.AsSpan((int)blockStart + p + 2, bytes), OpusRate);
              if (n <= 0 || n > MaxFrameSamples) break;
              if (skip > 0) skip -= n;   // leading repeat-prefix packets are dropped, as in DecodeOpus
              else
              {
                offset.Add((int)blockStart + p + 2);
                length.Add(bytes);
                start.Add(raw);
                raw += n;
              }
              p += 2 + bytes;
            }
          }
        }
        _offset = offset.ToArray();
        _length = length.ToArray();
        _start = start.ToArray();
        _count = _offset.Length;
        _raw = raw;
        _frame = new short[MaxFrameSamples * channels];
        long frames = Math.Max(0, raw - StreamedOpusRunIn);
        Frames = samples > 0 ? Math.Min(frames, samples) : frames;
        Seek(0);
      }

      public int Channels { get; }
      public int SampleRate => OpusRate;
      public long Frames { get; }

      public void Seek(long frame)
      {
        frame = Math.Clamp(frame, 0, Frames);
        long target = frame + StreamedOpusRunIn;
        // the packet that holds the target sample
        int k = Array.BinarySearch(_start, target);
        if (k < 0) k = ~k - 1;
        k = Math.Clamp(k, 0, _count);
        int first = Math.Max(0, k - PreRollPackets);
        _decoder = OpusCodecFactory.CreateDecoder(OpusRate, Channels, null);
        _next = first;
        _have = _at = 0;
        _discard = target - (first < _count ? _start[first] : _raw);
        _position = frame;
      }

      public int Read(Span<short> buffer, int frames)
      {
        int done = 0;
        while (done < frames && _position < Frames)
        {
          if (_at >= _have)
          {
            if (_next >= _count) break;
            int packet = _next++;
            int n = OpusPacketInfo.GetNumSamples(_data.AsSpan(_offset[packet], _length[packet]), OpusRate);
            int decoded = _decoder.Decode(_data.AsSpan(_offset[packet], _length[packet]), _frame.AsSpan(), MaxFrameSamples, false);
            if (decoded <= 0)
            {
              // a packet that does not decode: its length in silence, so that the times after it stay right
              decoded = n;
              Array.Clear(_frame, 0, n * Channels);
            }
            _have = decoded;
            _at = (int)Math.Min(_discard, decoded);
            _discard -= _at;
            continue;
          }
          int take = (int)Math.Min(Math.Min(_have - _at, frames - done), Frames - _position);
          _frame.AsSpan(_at * Channels, take * Channels).CopyTo(buffer.Slice(done * Channels));
          _at += take;
          done += take;
          _position += take;
        }
        return done;
      }
    }

    // Drops the leading Opus pre-skip and the trailing digital-silence padding so the buffer is
    // the real content and never ends on stray pad samples. Loud, abrupt content ends (music loop
    // points) are not silence and are left intact here - the player fades those out on playback.
    private static AwcDecodedAudio TrimOpus(AwcDecodedAudio audio)
    {
      int ch = audio.Channels;
      long frames = audio.FrameCount;
      if (ch <= 0 || frames <= 0) return audio;

      long start = Math.Min(OpusPreSkip, frames);
      long endExclusive = frames;
      // Walk back over trailing frames that are silence (the encoder's final-frame padding).
      while (endExclusive > start)
      {
        bool silent = true;
        for (int c = 0; c < ch; c++)
        {
          if (Math.Abs((int)audio.Pcm[(endExclusive - 1) * ch + c]) > SilenceThreshold) { silent = false; break; }
        }
        if (!silent) break;
        endExclusive--;
      }

      long len = Math.Max(0, endExclusive - start);
      if (start == 0 && len == frames) return audio;
      var trimmed = new short[len * ch];
      Array.Copy(audio.Pcm, start * ch, trimmed, 0, (int)(len * ch));
      return new AwcDecodedAudio(trimmed, ch, audio.SampleRate);
    }

    private static List<Span> BuildSpans(AwcStream stream, byte[] data)
    {
      var spans = new List<Span>();
      if (!stream.IsStreamed)
      {
        // Independent stream: the whole data chunk is one run.
        if (stream.DataOffset >= 0 && stream.DataSize > 0 && stream.DataOffset + stream.DataSize <= data.Length)
          spans.Add(new Span(stream.DataOffset, stream.DataSize, 0));
        return spans;
      }

      // Streamed music channel: gather this channel's sub-blocks from every big block.
      int channels = stream.MusicChannelCount <= 0 ? 1 : stream.MusicChannelCount;
      int which = stream.MusicChannel;
      long chunk = stream.BlockSize;
      long dataOffset = stream.DataOffset;
      long dataSize = stream.DataSize;
      if (which < 0 || which >= channels || chunk < 2048 || dataOffset < 0) return spans;

      for (int b = 0; b < stream.BlockCount; b++)
      {
        long at = dataOffset + (long)b * chunk;
        long remaining = dataSize - (long)b * chunk;
        if (remaining <= 0) break;
        long blockSize = Math.Min(chunk, remaining);
        if (at + channels * 24 > data.Length || blockSize < channels * 24) break;

        long subTotal = 0, before = 0;
        int entries = 0, skip = 0;
        for (int c = 0; c < channels; c++)
        {
          int rec = (int)at + c * 24;
          int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(rec + 4));
          if (count < 0 || count > blockSize / 2048) { count = 0; }
          if (c < which) before += count;
          if (c == which) { entries = count; skip = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(rec + 8)); }
          subTotal += count;
        }
        long header = ((long)channels * 24 + subTotal * 4 + 2047) & ~2047L;
        if (header > blockSize || subTotal * 2048 > blockSize - header) break;
        if (entries > 0)
        {
          long off = at + header + before * 2048;
          long size = (long)entries * 2048;
          if (off >= 0 && off + size <= data.Length)
            spans.Add(new Span(off, size, skip));
        }
      }
      return spans;
    }

    private static AwcDecodedAudio DecodePcm(List<Span> spans, byte[] data, int channels, int sampleRate, int maxSeconds)
    {
      long maxFrames = maxSeconds > 0 ? (long)maxSeconds * Math.Max(1, sampleRate) : long.MaxValue;
      var buffer = new GrowBuffer(0);
      long frames = 0;
      foreach (var span in spans)
      {
        long end = span.Offset + span.Size;
        for (long at = span.Offset; at + 2 <= end && frames < maxFrames; at += 2)
        {
          buffer.Add(BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan((int)at)));
          if (buffer.Count % channels == 0) frames++;
        }
      }
      return new AwcDecodedAudio(buffer.ToArray(), channels, sampleRate <= 0 ? OpusRate : sampleRate);
    }

    // GTA VI (Xbox) codec 2: 32-bit float samples.
    private static AwcDecodedAudio DecodeFloat(List<Span> spans, byte[] data, int channels, int sampleRate, int maxSeconds)
    {
      long maxFrames = maxSeconds > 0 ? (long)maxSeconds * Math.Max(1, sampleRate) : long.MaxValue;
      var buffer = new GrowBuffer(0);
      long frames = 0;
      foreach (var span in spans)
      {
        long end = span.Offset + span.Size;
        for (long at = span.Offset; at + 4 <= end && frames < maxFrames; at += 4)
        {
          buffer.Add(ToShort(BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan((int)at))));
          if (buffer.Count % channels == 0) frames++;
        }
      }
      return new AwcDecodedAudio(buffer.ToArray(), channels, sampleRate <= 0 ? OpusRate : sampleRate);
    }

    private static short ToShort(float f) => (short)Math.Clamp((int)MathF.Round(f * 32767f), short.MinValue, short.MaxValue);

    // GTA VI (PlayStation 5) codec 7: MPEG-1 Layer III frames, back to back (Mp3Decoder, ported from FFmpeg).
    // The encoder's and decoder's delay (576 + 529 = 1105 samples of near silence at the start, MP3's standard)
    // is cut off: measured against the Xbox build's XMA2 of the same sounds (vehicle engines), which then line up
    // sample for sample. The stream's sample count cuts off the last frame's padding.
    private const int Mp3Delay = 1105;

    private static AwcDecodedAudio DecodeMp3(AwcStream stream, List<Span> spans, byte[] data, int channels, int maxSeconds)
    {
      var decoder = new Mp3Decoder();
      var samples = new List<float>();
      long max = maxSeconds > 0 ? (long)maxSeconds * Math.Max(1, stream.SampleRate) : 0;
      if (stream.Samples > 0) max = max > 0 ? Math.Min(max, stream.Samples) : stream.Samples;
      foreach (var span in spans)
        decoder.DecodeAll(data.AsSpan((int)span.Offset, (int)span.Size), samples, max > 0 ? max + Mp3Delay : 0);
      int ch = decoder.Channels > 0 ? decoder.Channels : channels;
      int rate = decoder.SampleRate > 0 ? decoder.SampleRate : stream.SampleRate;
      int skip = Math.Min(Mp3Delay * ch, samples.Count);
      var pcm = new short[samples.Count - skip];
      for (int i = 0; i < pcm.Length; i++) pcm[i] = ToShort(samples[skip + i]);
      return new AwcDecodedAudio(pcm, ch, rate);
    }

    // GTA VI (Xbox) codec 5: XMA2 packets (XmaDecoder, WMA Pro ported from FFmpeg).
    private static AwcDecodedAudio DecodeXma2(AwcStream stream, List<Span> spans, byte[] data, int channels, int maxSeconds)
    {
      var decoder = new XmaDecoder(channels, stream.SampleRate);
      var samples = new List<float>();
      long max = maxSeconds > 0 ? (long)maxSeconds * Math.Max(1, stream.SampleRate) : 0;
      if (stream.Samples > 0) max = max > 0 ? Math.Min(max, stream.Samples) : stream.Samples;
      foreach (var span in spans)
        decoder.DecodeAll(data.AsSpan((int)span.Offset, (int)span.Size), samples, max);
      var pcm = new short[samples.Count];
      for (int i = 0; i < pcm.Length; i++) pcm[i] = ToShort(samples[i]);
      return new AwcDecodedAudio(pcm, channels, stream.SampleRate);
    }

    private static AwcDecodedAudio DecodeOpus(List<Span> spans, byte[] data, int channels, int maxSeconds)
    {
      IOpusDecoder decoder = OpusCodecFactory.CreateDecoder(OpusRate, channels, null);
      long maxFrames = maxSeconds > 0 ? (long)maxSeconds * OpusRate : long.MaxValue;
      var buffer = new GrowBuffer(OpusRate * channels);
      short[] frame = new short[MaxFrameSamples * channels];
      long frames = 0;

      foreach (var span in spans)
      {
        if (frames >= maxFrames) break;
        int skip = span.SkipSamples;
        long end = span.Offset + span.Size;
        for (long blockStart = span.Offset; blockStart < end && frames < maxFrames; blockStart += 2048)
        {
          int blockLen = (int)Math.Min(2048, end - blockStart);
          int p = 0;
          while (p + 2 <= blockLen)
          {
            int bytes = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)blockStart + p));
            if (bytes == 0) break;                 // padding sentinel: rest of the block is empty
            if (bytes > blockLen - p - 2) break;   // packet would cross the block boundary
            var packet = data.AsSpan((int)blockStart + p + 2, bytes);

            int n = OpusPacketInfo.GetNumSamples(packet, OpusRate);
            if (n <= 0 || n > MaxFrameSamples) break;

            if (skip > 0)
            {
              // Leading repeat-prefix packets are dropped without decoding (as the reference does).
              skip -= n;
            }
            else
            {
              int decoded = decoder.Decode(packet, frame.AsSpan(), MaxFrameSamples, false);
              if (decoded <= 0) break;
              int take = decoded;
              if (frames + take > maxFrames) take = (int)(maxFrames - frames);
              buffer.AddRange(frame, take * channels);
              frames += take;
            }
            p += 2 + bytes;
            if (frames >= maxFrames) break;
          }
        }
      }
      return new AwcDecodedAudio(buffer.ToArray(), channels, OpusRate);
    }

    // RDR2 Vorbis: the data is a run of 2048-byte blocks of packets, each after its u16 length (0 ends a block),
    // like the Opus framing above; the three header packets come from the format chunk. NVorbis decodes them
    // directly (no Ogg container); the last packet carries the stream's sample count so the padding is cut off.
    private static AwcDecodedAudio DecodeVorbis(AwcStream stream, List<Span> spans, byte[] data, int channels, int maxSeconds)
    {
      var packets = new List<byte[]>(stream.VorbisHeaders);
      foreach (var span in spans)
      {
        long end = span.Offset + span.Size;
        for (long blockStart = span.Offset; blockStart < end; blockStart += 2048)
        {
          int blockLen = (int)Math.Min(2048, end - blockStart);
          int p = 0;
          while (p + 2 <= blockLen)
          {
            int bytes = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)blockStart + p));
            if (bytes == 0 || bytes > blockLen - p - 2) break;
            packets.Add(data.AsSpan((int)blockStart + p + 2, bytes).ToArray());
            p += 2 + bytes;
          }
        }
      }

      var decoder = new NVorbis.StreamDecoder(new VorbisPackets(packets, stream.Samples)) { ClipSamples = true };
      int rate = decoder.SampleRate > 0 ? decoder.SampleRate : stream.SampleRate;
      int ch = decoder.Channels > 0 ? decoder.Channels : channels;
      long maxFrames = maxSeconds > 0 ? (long)maxSeconds * rate : long.MaxValue;
      if (stream.Samples > 0) maxFrames = Math.Min(maxFrames, stream.Samples);
      var buffer = new GrowBuffer(rate * ch);
      var floats = new float[4096 * ch];
      var shorts = new short[floats.Length];
      long frames = 0;
      while (frames < maxFrames)
      {
        int read = decoder.Read(floats, 0, floats.Length);
        if (read <= 0) break;
        int take = read / ch;
        if (frames + take > maxFrames) take = (int)(maxFrames - frames);
        for (int i = 0; i < take * ch; i++)
          shorts[i] = (short)Math.Clamp((int)MathF.Round(floats[i] * 32767f), short.MinValue, short.MaxValue);
        buffer.AddRange(shorts, take * ch);
        frames += take;
      }
      return new AwcDecodedAudio(buffer.ToArray(), ch, rate);
    }

    /// <summary>Hands NVorbis the packets of one stream in order (headers first); no seeking.</summary>
    private sealed class VorbisPackets : NVorbis.Contracts.IPacketProvider
    {
      private readonly List<byte[]> _packets;
      private readonly long _samples;
      private int _next;

      public VorbisPackets(List<byte[]> packets, long samples) { _packets = packets; _samples = samples; }

      public bool CanSeek => false;
      public int StreamSerial => 0;
      public long GetGranuleCount() => _samples;
      public NVorbis.Contracts.IPacket GetNextPacket() => _next < _packets.Count ? Make(_next++) : null;
      public NVorbis.Contracts.IPacket PeekNextPacket() => _next < _packets.Count ? Make(_next) : null;
      public long SeekTo(long granulePos, int preRoll, NVorbis.Contracts.GetPacketGranuleCount getPacketGranuleCount)
        => throw new NotSupportedException();

      private NVorbis.Contracts.IPacket Make(int i)
      {
        var packet = new VorbisPacket(_packets[i]);
        if (i == _packets.Count - 1)
        {
          packet.IsEndOfStream = true;
          if (_samples > 0) packet.GranulePosition = _samples;
        }
        return packet;
      }
    }

    private sealed class VorbisPacket : NVorbis.DataPacket
    {
      private readonly byte[] _data;
      private int _pos;
      public VorbisPacket(byte[] data) { _data = data; }
      protected override int TotalBits => _data.Length * 8;
      protected override int ReadNextByte() => _pos < _data.Length ? _data[_pos++] : -1;
      public override void Reset() { _pos = 0; base.Reset(); }
    }

    /// <summary>A simple doubling short[] accumulator, to avoid List&lt;short&gt; churn on long tracks.</summary>
    private sealed class GrowBuffer
    {
      private short[] _data;
      public GrowBuffer(int capacity) { _data = new short[Math.Max(1024, capacity)]; }
      public int Count { get; private set; }

      public void Add(short value)
      {
        if (Count >= _data.Length) Array.Resize(ref _data, _data.Length * 2);
        _data[Count++] = value;
      }

      public void AddRange(short[] source, int count)
      {
        if (Count + count > _data.Length)
        {
          int size = _data.Length;
          while (size < Count + count) size *= 2;
          Array.Resize(ref _data, size);
        }
        Array.Copy(source, 0, _data, Count, count);
        Count += count;
      }

      public short[] ToArray()
      {
        if (Count == _data.Length) return _data;
        var result = new short[Count];
        Array.Copy(_data, result, Count);
        return result;
      }
    }
  }
}
