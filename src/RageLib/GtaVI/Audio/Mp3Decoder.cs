/**********************************************************************\

 RageLib - SparkIV
 MPEG-1/2/2.5 Layer III (MP3) decoder, the PlayStation 5 build's AWC codec 7.
 Ported to C# by reditec, 2026-11-30.

 Ported to C# from FFmpeg's float MP3 decoder (libavcodec: mpegaudiodec_template.c,
 mpegaudiodec_float.c, mpegaudiodsp_template.c, mpegaudiodsp.c, dct32_template.c,
 mpegaudiodec_common.c, mpegaudiodecheader.c, mpegaudiodata.c, mpegaudiotabs.h,
 mpegaudio_tablegen.h, mpegaudiodsp_data.c; FFmpeg n7.1).
 Copyright (c) 2001, 2002 Fabrice Bellard, (c) 2010 Michael Niedermayer and the
 FFmpeg developers. FFmpeg is licensed under the GNU LGPL 2.1 or later; as LGPL 2.1
 section 3 allows, this port is distributed under the GNU GPL version 3 or later,
 like the rest of SparkIV. Only Layer III is ported. The bit reservoir is kept in
 one buffer of the previous frames' main data (as libmad and minimp3 do) instead of
 FFmpeg's two bit readers; the decoded values are the same.

 This program is free software: you can redistribute it and/or modify
 it under the terms of the GNU General Public License as published by
 the Free Software Foundation, either version 3 of the License, or
 (at your option) any later version.

 This program is distributed in the hope that it will be useful,
 but WITHOUT ANY WARRANTY; without even the implied warranty of
 MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 General Public License for more details.

\**********************************************************************/

using System;
using System.Collections.Generic;

namespace RageLib.GtaVI.Audio
{
  /// <summary>Decodes a run of MP3 (Layer III) frames to interleaved float samples.</summary>
  public sealed class Mp3Decoder
  {
    private const int SbLimit = 32, MdctBufSize = 40;
    private const double ImdctScalar = 1.759;

    // ── header ────────────────────────────────────────────────────────

    private int _lsf, _sampleRateIndex, _errorProtection, _mode, _modeExt, _channels, _frameSize, _sampleRate;

    /// <summary>Sample rate of the frames decoded so far (0 before the first).</summary>
    public int SampleRate => _sampleRate;
    /// <summary>Channels of the frames decoded so far (0 before the first).</summary>
    public int Channels => _channels;

    private static readonly ushort[,,] BitrateTab =
    {
      { { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 },
        { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 },
        { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 } },
      { { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 },
        { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 },
        { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 } },
    };
    private static readonly int[] FreqTab = { 44100, 48000, 32000 };

    /// <summary>Whether the four bytes are a Layer III frame header SparkIV can decode (ff_mpa_check_header + layer 3, not free format).</summary>
    public static bool IsHeader(uint h) =>
      (h & 0xFFE00000) == 0xFFE00000 && ((h >> 17) & 3) == 1 && ((h >> 12) & 0xF) != 0xF && ((h >> 12) & 0xF) != 0 &&
      ((h >> 10) & 3) != 3 && ((h >> 19) & 3) != 1;

    private bool DecodeHeader(uint header)
    {
      if (!IsHeader(header)) return false;
      int mpeg25;
      if ((header & (1 << 20)) != 0) { _lsf = (header & (1 << 19)) != 0 ? 0 : 1; mpeg25 = 0; }
      else { _lsf = 1; mpeg25 = 1; }
      int sri = (int)(header >> 10) & 3;
      int rate = FreqTab[sri] >> (_lsf + mpeg25);
      _sampleRateIndex = sri + 3 * (_lsf + mpeg25);
      _errorProtection = (int)((header >> 16) & 1) ^ 1;
      int bitrateIndex = (int)(header >> 12) & 0xF;
      int padding = (int)(header >> 9) & 1;
      _mode = (int)(header >> 6) & 3;
      _modeExt = (int)(header >> 4) & 3;
      int channels = _mode == 3 ? 1 : 2;
      if (_channels != 0 && channels != _channels) return false; // a stream doesn't change its channels
      _channels = channels;
      _sampleRate = rate;
      int kbps = BitrateTab[_lsf, 2, bitrateIndex];
      _frameSize = kbps * 144000 / (rate << _lsf) + padding;
      return true;
    }

    // ── tables ────────────────────────────────────────────────────────

    private static readonly byte[,] SlenTable =
    {
      { 0, 0, 0, 0, 3, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4 },
      { 0, 1, 2, 3, 0, 1, 2, 3, 1, 2, 3, 1, 2, 3, 2, 3 },
    };

    private static readonly byte[,,] LsfNsfTable =
    {
      { { 6, 5, 5, 5 }, { 9, 9, 9, 9 }, { 6, 9, 9, 9 } },
      { { 6, 5, 7, 3 }, { 9, 9, 12, 6 }, { 6, 9, 12, 6 } },
      { { 11, 10, 0, 0 }, { 18, 18, 0, 0 }, { 15, 18, 0, 0 } },
      { { 7, 7, 7, 0 }, { 12, 12, 12, 0 }, { 6, 15, 12, 0 } },
      { { 6, 6, 6, 3 }, { 12, 9, 9, 6 }, { 6, 12, 9, 6 } },
      { { 8, 8, 5, 0 }, { 15, 12, 9, 0 }, { 6, 18, 9, 0 } },
    };

    private static readonly byte[][] BandSizeLong =
    {
      new byte[] { 4, 4, 4, 4, 4, 4, 6, 6, 8, 8, 10, 12, 16, 20, 24, 28, 34, 42, 50, 54, 76, 158 },
      new byte[] { 4, 4, 4, 4, 4, 4, 6, 6, 6, 8, 10, 12, 16, 18, 22, 28, 34, 40, 46, 54, 54, 192 },
      new byte[] { 4, 4, 4, 4, 4, 4, 6, 6, 8, 10, 12, 16, 20, 24, 30, 38, 46, 56, 68, 84, 102, 26 },
      new byte[] { 6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 38, 46, 52, 60, 68, 58, 54 },
      new byte[] { 6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 18, 22, 26, 32, 38, 46, 54, 62, 70, 76, 36 },
      new byte[] { 6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 38, 46, 52, 60, 68, 58, 54 },
      new byte[] { 6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 38, 46, 52, 60, 68, 58, 54 },
      new byte[] { 6, 6, 6, 6, 6, 6, 8, 10, 12, 14, 16, 20, 24, 28, 32, 38, 46, 52, 60, 68, 58, 54 },
      new byte[] { 12, 12, 12, 12, 12, 12, 16, 20, 24, 28, 32, 40, 48, 56, 64, 76, 90, 2, 2, 2, 2, 2 },
    };

    private static readonly byte[][] BandSizeShort =
    {
      new byte[] { 4, 4, 4, 4, 6, 8, 10, 12, 14, 18, 22, 30, 56 },
      new byte[] { 4, 4, 4, 4, 6, 6, 10, 12, 14, 16, 20, 26, 66 },
      new byte[] { 4, 4, 4, 4, 6, 8, 12, 16, 20, 26, 34, 42, 12 },
      new byte[] { 4, 4, 4, 6, 6, 8, 10, 14, 18, 26, 32, 42, 18 },
      new byte[] { 4, 4, 4, 6, 8, 10, 12, 14, 18, 24, 32, 44, 12 },
      new byte[] { 4, 4, 4, 6, 8, 10, 12, 14, 18, 24, 30, 40, 18 },
      new byte[] { 4, 4, 4, 6, 8, 10, 12, 14, 18, 24, 30, 40, 18 },
      new byte[] { 4, 4, 4, 6, 8, 10, 12, 14, 18, 24, 30, 40, 18 },
      new byte[] { 8, 8, 8, 12, 16, 20, 24, 28, 36, 2, 2, 2, 26 },
    };

    private static readonly byte[][] Pretab =
    {
      new byte[22],
      new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 3, 2, 0 },
    };

    // { table index (0 = all zero), linbits } per table_select
    private static readonly byte[,] HuffData =
    {
      { 0, 0 }, { 1, 0 }, { 2, 0 }, { 3, 0 }, { 0, 0 }, { 4, 0 }, { 5, 0 }, { 6, 0 },
      { 7, 0 }, { 8, 0 }, { 9, 0 }, { 10, 0 }, { 11, 0 }, { 12, 0 }, { 0, 0 }, { 13, 0 },
      { 14, 1 }, { 14, 2 }, { 14, 3 }, { 14, 4 }, { 14, 6 }, { 14, 8 }, { 14, 10 }, { 14, 13 },
      { 15, 4 }, { 15, 5 }, { 15, 6 }, { 15, 7 }, { 15, 8 }, { 15, 9 }, { 15, 11 }, { 15, 13 },
    };

    private static readonly byte[] HuffLens =
    {
      3, 3, 2, 1,
      6, 6, 5, 5, 5, 3, 3, 3, 1,
      6, 6, 5, 5, 5, 3, 2, 2, 2,
      8, 8, 7, 6, 7, 7, 7, 7, 6, 6, 6, 6, 3, 3, 3, 1,
      7, 7, 6, 6, 6, 5, 5, 5, 5, 4, 4, 4, 3, 2, 3, 3,
      10, 10, 10, 10, 9, 9, 9, 9, 8, 8, 9, 9, 8, 9, 9, 8, 8, 7, 7,
      7, 8, 8, 8, 8, 7, 7, 7, 7, 6, 5, 6, 6, 4, 3, 3, 1,
      11, 11, 10, 9, 10, 10, 9, 9, 9, 8, 8, 9, 9, 9, 9, 8, 8, 8, 7,
      8, 8, 8, 8, 8, 8, 8, 8, 6, 6, 6, 4, 4, 2, 3, 3, 2,
      9, 9, 8, 8, 9, 9, 8, 8, 8, 8, 7, 7, 7, 8, 8, 7, 7, 7, 7,
      6, 6, 6, 6, 5, 5, 6, 6, 5, 5, 4, 4, 4, 3, 3, 3, 3,
      11, 11, 11, 11, 11, 11, 10, 10, 10, 10, 10, 10, 10, 11, 11, 10, 9, 9, 10,
      10, 9, 9, 10, 10, 9, 10, 10, 8, 8, 9, 9, 10, 10, 9, 9, 10, 10, 8,
      8, 8, 9, 9, 9, 9, 9, 9, 8, 8, 8, 8, 8, 8, 7, 7, 7, 7, 6,
      6, 6, 6, 4, 3, 3, 1,
      10, 10, 10, 10, 10, 10, 10, 11, 11, 10, 10, 9, 9, 9, 10, 10, 10, 10, 8,
      8, 9, 9, 7, 8, 8, 8, 8, 8, 9, 9, 9, 9, 8, 7, 8, 8, 7, 7,
      8, 8, 8, 9, 9, 8, 8, 8, 8, 8, 8, 7, 7, 6, 6, 7, 7, 6, 5,
      4, 5, 5, 3, 3, 3, 2,
      10, 10, 9, 9, 9, 9, 9, 9, 9, 8, 8, 9, 9, 8, 8, 8, 8, 8, 8,
      9, 9, 8, 8, 8, 8, 8, 9, 9, 7, 7, 7, 8, 8, 8, 8, 8, 8, 7,
      7, 7, 7, 8, 8, 7, 7, 7, 6, 6, 6, 6, 7, 7, 6, 5, 5, 5, 4,
      4, 5, 5, 4, 3, 3, 3,
      19, 19, 18, 17, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 17, 17, 15, 15, 16,
      16, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 16, 16, 15, 16, 16, 14, 14, 15,
      15, 15, 15, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 15, 15, 14, 13, 14,
      14, 13, 13, 14, 14, 13, 14, 14, 13, 14, 14, 13, 14, 14, 13, 13, 14, 14, 12,
      12, 12, 13, 13, 13, 13, 13, 13, 12, 13, 13, 12, 12, 13, 13, 13, 13, 13, 13,
      13, 13, 13, 13, 13, 13, 12, 12, 13, 13, 12, 12, 12, 12, 13, 13, 13, 13, 12,
      13, 13, 12, 11, 12, 12, 12, 12, 12, 12, 12, 12, 11, 11, 11, 11, 12, 12, 11,
      11, 12, 12, 11, 12, 12, 12, 12, 11, 11, 12, 12, 11, 12, 12, 11, 12, 12, 11,
      12, 12, 10, 10, 10, 11, 11, 11, 11, 11, 11, 11, 11, 10, 10, 10, 10, 11, 11,
      10, 11, 11, 10, 11, 11, 11, 11, 10, 10, 11, 11, 10, 10, 11, 11, 11, 11, 11,
      11, 9, 9, 10, 10, 10, 10, 10, 11, 11, 9, 9, 9, 10, 10, 9, 9, 10, 10,
      10, 10, 10, 10, 10, 10, 10, 10, 8, 9, 9, 9, 9, 9, 9, 10, 10, 9, 9,
      9, 8, 8, 9, 9, 9, 9, 9, 9, 8, 7, 8, 8, 8, 8, 7, 7, 7, 7,
      7, 6, 6, 6, 6, 4, 4, 3, 1,
      13, 13, 13, 13, 12, 13, 13, 13, 13, 13, 13, 12, 13, 13, 12, 12, 12, 12, 12,
      12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 13,
      13, 11, 11, 12, 12, 12, 12, 11, 11, 11, 11, 11, 11, 12, 12, 11, 11, 11, 11,
      11, 11, 11, 11, 12, 12, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11,
      11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 12, 12, 11, 11, 11, 11, 11,
      11, 10, 11, 11, 11, 11, 11, 11, 10, 10, 11, 11, 10, 10, 10, 10, 11, 11, 10,
      10, 10, 10, 10, 10, 10, 11, 11, 10, 10, 10, 10, 10, 11, 11, 9, 10, 10, 10,
      10, 10, 10, 10, 10, 10, 10, 10, 10, 9, 10, 10, 10, 10, 9, 10, 10, 9, 10,
      10, 10, 10, 10, 10, 10, 10, 9, 9, 9, 9, 9, 9, 9, 10, 10, 9, 9, 9,
      9, 9, 9, 10, 10, 9, 9, 9, 9, 9, 9, 8, 9, 9, 9, 9, 9, 9, 9,
      9, 9, 9, 8, 8, 8, 8, 9, 9, 9, 9, 9, 9, 9, 9, 8, 8, 8, 8,
      8, 8, 9, 9, 8, 8, 8, 8, 8, 8, 8, 9, 9, 8, 7, 8, 8, 7, 7,
      7, 7, 8, 8, 7, 7, 7, 7, 7, 6, 7, 7, 6, 6, 7, 7, 6, 6, 6,
      5, 5, 5, 5, 5, 3, 4, 4, 3,
      11, 11, 11, 11, 11, 11, 11, 11, 10, 11, 11, 11, 11, 10, 10, 10, 10, 10, 8,
      10, 10, 9, 9, 9, 9, 10, 16, 17, 17, 15, 15, 16, 16, 14, 15, 15, 14, 14,
      15, 15, 14, 14, 15, 15, 15, 15, 14, 15, 15, 14, 13, 8, 9, 9, 8, 8, 13,
      14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 13, 13, 14, 14, 14, 14, 13, 14, 14,
      13, 13, 13, 14, 14, 14, 14, 13, 13, 14, 14, 13, 14, 14, 12, 13, 13, 13, 13,
      13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 12, 13, 13, 13, 13, 13, 13, 12, 13,
      13, 12, 12, 13, 13, 11, 12, 12, 12, 12, 12, 12, 12, 13, 13, 11, 12, 12, 12,
      12, 11, 12, 12, 12, 12, 12, 12, 12, 12, 11, 12, 12, 11, 11, 11, 11, 12, 12,
      12, 12, 12, 12, 12, 12, 11, 12, 12, 11, 12, 12, 11, 12, 12, 11, 12, 12, 11,
      10, 10, 11, 11, 11, 11, 11, 11, 10, 10, 11, 11, 10, 10, 11, 11, 11, 11, 11,
      11, 11, 11, 10, 11, 11, 10, 10, 10, 11, 11, 10, 10, 11, 11, 10, 10, 11, 11,
      10, 9, 9, 10, 10, 10, 10, 10, 10, 9, 9, 9, 10, 10, 9, 10, 10, 9, 9,
      8, 9, 9, 9, 9, 9, 9, 9, 9, 8, 8, 9, 9, 8, 8, 7, 7, 8, 8,
      7, 6, 6, 6, 6, 4, 4, 3, 1,
      8, 8, 8, 8, 8, 8, 8, 8, 7, 8, 8, 7, 7, 8, 8, 7, 7, 7, 7,
      7, 7, 7, 7, 7, 7, 7, 7, 8, 8, 9, 11, 11, 11, 11, 11, 11, 11, 11,
      11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11,
      11, 4, 11, 11, 11, 11, 12, 12, 11, 10, 11, 11, 10, 10, 10, 10, 11, 11, 10,
      10, 10, 10, 11, 11, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
      10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
      10, 10, 10, 10, 10, 10, 11, 11, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
      10, 10, 11, 11, 10, 11, 11, 10, 9, 10, 10, 10, 10, 11, 11, 10, 9, 9, 10,
      10, 9, 10, 10, 10, 10, 9, 9, 10, 10, 9, 9, 9, 9, 9, 9, 9, 9, 9,
      9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
      9, 9, 9, 9, 9, 9, 9, 9, 10, 10, 9, 9, 9, 10, 10, 8, 9, 9, 8,
      8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 9, 9, 8, 8, 8, 8, 8,
      8, 9, 9, 7, 8, 8, 7, 7, 7, 7, 7, 8, 8, 7, 7, 6, 6, 7, 7,
      6, 5, 5, 6, 6, 4, 4, 4, 4,
    };

    private static readonly byte[] HuffSymbols =
    {
      0x11, 0x01, 0x10, 0x00,
      0x22, 0x02, 0x12, 0x21, 0x20, 0x11, 0x01, 0x10, 0x00,
      0x22, 0x02, 0x12, 0x21, 0x20, 0x10, 0x11, 0x01, 0x00,
      0x33, 0x23, 0x32, 0x31, 0x13, 0x03, 0x30, 0x22, 0x12, 0x21, 0x02, 0x20, 0x11, 0x01, 0x10, 0x00,
      0x33, 0x03, 0x23, 0x32, 0x30, 0x13, 0x31, 0x22, 0x02, 0x12, 0x21, 0x20, 0x01, 0x11, 0x10, 0x00,
      0x55, 0x45, 0x54, 0x53, 0x35, 0x44, 0x25, 0x52, 0x15, 0x51, 0x05, 0x34,
      0x50, 0x43, 0x33, 0x24, 0x42, 0x14, 0x41, 0x40, 0x04, 0x23, 0x32, 0x03,
      0x13, 0x31, 0x30, 0x22, 0x12, 0x21, 0x02, 0x20, 0x11, 0x01, 0x10, 0x00,
      0x55, 0x54, 0x45, 0x53, 0x35, 0x44, 0x25, 0x52, 0x05, 0x15, 0x51, 0x34,
      0x43, 0x50, 0x33, 0x24, 0x42, 0x14, 0x41, 0x04, 0x40, 0x23, 0x32, 0x13,
      0x31, 0x03, 0x30, 0x22, 0x02, 0x20, 0x12, 0x21, 0x11, 0x01, 0x10, 0x00,
      0x55, 0x45, 0x35, 0x53, 0x54, 0x05, 0x44, 0x25, 0x52, 0x15, 0x51, 0x34,
      0x43, 0x50, 0x04, 0x24, 0x42, 0x33, 0x40, 0x14, 0x41, 0x23, 0x32, 0x13,
      0x31, 0x03, 0x30, 0x22, 0x02, 0x12, 0x21, 0x20, 0x11, 0x01, 0x10, 0x00,
      0x77, 0x67, 0x76, 0x57, 0x75, 0x66, 0x47, 0x74, 0x56, 0x65, 0x37, 0x73,
      0x46, 0x55, 0x54, 0x63, 0x27, 0x72, 0x64, 0x07, 0x70, 0x62, 0x45, 0x35,
      0x06, 0x53, 0x44, 0x17, 0x71, 0x36, 0x26, 0x25, 0x52, 0x15, 0x51, 0x34,
      0x43, 0x16, 0x61, 0x60, 0x05, 0x50, 0x24, 0x42, 0x33, 0x04, 0x14, 0x41,
      0x40, 0x23, 0x32, 0x03, 0x13, 0x31, 0x30, 0x22, 0x12, 0x21, 0x02, 0x20,
      0x11, 0x01, 0x10, 0x00,
      0x77, 0x67, 0x76, 0x75, 0x66, 0x47, 0x74, 0x57, 0x55, 0x56, 0x65, 0x37,
      0x73, 0x46, 0x45, 0x54, 0x35, 0x53, 0x27, 0x72, 0x64, 0x07, 0x71, 0x17,
      0x70, 0x36, 0x63, 0x60, 0x44, 0x25, 0x52, 0x05, 0x15, 0x62, 0x26, 0x06,
      0x16, 0x61, 0x51, 0x34, 0x50, 0x43, 0x33, 0x24, 0x42, 0x14, 0x41, 0x04,
      0x40, 0x23, 0x32, 0x13, 0x31, 0x03, 0x30, 0x22, 0x21, 0x12, 0x02, 0x20,
      0x11, 0x01, 0x10, 0x00,
      0x77, 0x67, 0x76, 0x57, 0x75, 0x66, 0x47, 0x74, 0x65, 0x56, 0x37, 0x73,
      0x55, 0x27, 0x72, 0x46, 0x64, 0x17, 0x71, 0x07, 0x70, 0x36, 0x63, 0x45,
      0x54, 0x44, 0x06, 0x05, 0x26, 0x62, 0x61, 0x16, 0x60, 0x35, 0x53, 0x25,
      0x52, 0x15, 0x51, 0x34, 0x43, 0x50, 0x04, 0x24, 0x42, 0x14, 0x33, 0x41,
      0x23, 0x32, 0x40, 0x03, 0x30, 0x13, 0x31, 0x22, 0x12, 0x21, 0x02, 0x20,
      0x00, 0x11, 0x01, 0x10,
      0xFE, 0xFC, 0xFD, 0xED, 0xFF, 0xEF, 0xDF, 0xEE, 0xCF, 0xDE, 0xBF, 0xFB,
      0xCE, 0xDC, 0xAF, 0xE9, 0xEC, 0xDD, 0xFA, 0xCD, 0xBE, 0xEB, 0x9F, 0xF9,
      0xEA, 0xBD, 0xDB, 0x8F, 0xF8, 0xCC, 0xAE, 0x9E, 0x8E, 0x7F, 0x7E, 0xF7,
      0xDA, 0xAD, 0xBC, 0xCB, 0xF6, 0x6F, 0xE8, 0x5F, 0x9D, 0xD9, 0xF5, 0xE7,
      0xAC, 0xBB, 0x4F, 0xF4, 0xCA, 0xE6, 0xF3, 0x3F, 0x8D, 0xD8, 0x2F, 0xF2,
      0x6E, 0x9C, 0x0F, 0xC9, 0x5E, 0xAB, 0x7D, 0xD7, 0x4E, 0xC8, 0xD6, 0x3E,
      0xB9, 0x9B, 0xAA, 0x1F, 0xF1, 0xF0, 0xBA, 0xE5, 0xE4, 0x8C, 0x6D, 0xE3,
      0xE2, 0x2E, 0x0E, 0x1E, 0xE1, 0xE0, 0x5D, 0xD5, 0x7C, 0xC7, 0x4D, 0x8B,
      0xB8, 0xD4, 0x9A, 0xA9, 0x6C, 0xC6, 0x3D, 0xD3, 0x7B, 0x2D, 0xD2, 0x1D,
      0xB7, 0x5C, 0xC5, 0x99, 0x7A, 0xC3, 0xA7, 0x97, 0x4B, 0xD1, 0x0D, 0xD0,
      0x8A, 0xA8, 0x4C, 0xC4, 0x6B, 0xB6, 0x3C, 0x2C, 0xC2, 0x5B, 0xB5, 0x89,
      0x1C, 0xC1, 0x98, 0x0C, 0xC0, 0xB4, 0x6A, 0xA6, 0x79, 0x3B, 0xB3, 0x88,
      0x5A, 0x2B, 0xA5, 0x69, 0xA4, 0x78, 0x87, 0x94, 0x77, 0x76, 0xB2, 0x1B,
      0xB1, 0x0B, 0xB0, 0x96, 0x4A, 0x3A, 0xA3, 0x59, 0x95, 0x2A, 0xA2, 0x1A,
      0xA1, 0x0A, 0x68, 0xA0, 0x86, 0x49, 0x93, 0x39, 0x58, 0x85, 0x67, 0x29,
      0x92, 0x57, 0x75, 0x38, 0x83, 0x66, 0x47, 0x74, 0x56, 0x65, 0x73, 0x19,
      0x91, 0x09, 0x90, 0x48, 0x84, 0x72, 0x46, 0x64, 0x28, 0x82, 0x18, 0x37,
      0x27, 0x17, 0x71, 0x55, 0x07, 0x70, 0x36, 0x63, 0x45, 0x54, 0x26, 0x62,
      0x35, 0x81, 0x08, 0x80, 0x16, 0x61, 0x06, 0x60, 0x53, 0x44, 0x25, 0x52,
      0x05, 0x15, 0x51, 0x34, 0x43, 0x50, 0x24, 0x42, 0x33, 0x14, 0x41, 0x04,
      0x40, 0x23, 0x32, 0x13, 0x31, 0x03, 0x30, 0x22, 0x12, 0x21, 0x02, 0x20,
      0x11, 0x01, 0x10, 0x00,
      0xFF, 0xEF, 0xFE, 0xDF, 0xEE, 0xFD, 0xCF, 0xFC, 0xDE, 0xED, 0xBF, 0xFB,
      0xCE, 0xEC, 0xDD, 0xAF, 0xFA, 0xBE, 0xEB, 0xCD, 0xDC, 0x9F, 0xF9, 0xEA,
      0xBD, 0xDB, 0x8F, 0xF8, 0xCC, 0x9E, 0xE9, 0x7F, 0xF7, 0xAD, 0xDA, 0xBC,
      0x6F, 0xAE, 0x0F, 0xCB, 0xF6, 0x8E, 0xE8, 0x5F, 0x9D, 0xF5, 0x7E, 0xE7,
      0xAC, 0xCA, 0xBB, 0xD9, 0x8D, 0x4F, 0xF4, 0x3F, 0xF3, 0xD8, 0xE6, 0x2F,
      0xF2, 0x6E, 0xF0, 0x1F, 0xF1, 0x9C, 0xC9, 0x5E, 0xAB, 0xBA, 0xE5, 0x7D,
      0xD7, 0x4E, 0xE4, 0x8C, 0xC8, 0x3E, 0x6D, 0xD6, 0xE3, 0x9B, 0xB9, 0x2E,
      0xAA, 0xE2, 0x1E, 0xE1, 0x0E, 0xE0, 0x5D, 0xD5, 0x7C, 0xC7, 0x4D, 0x8B,
      0xD4, 0xB8, 0x9A, 0xA9, 0x6C, 0xC6, 0x3D, 0xD3, 0xD2, 0x2D, 0x0D, 0x1D,
      0x7B, 0xB7, 0xD1, 0x5C, 0xD0, 0xC5, 0x8A, 0xA8, 0x4C, 0xC4, 0x6B, 0xB6,
      0x99, 0x0C, 0x3C, 0xC3, 0x7A, 0xA7, 0xA6, 0xC0, 0x0B, 0xC2, 0x2C, 0x5B,
      0xB5, 0x1C, 0x89, 0x98, 0xC1, 0x4B, 0xB4, 0x6A, 0x3B, 0x79, 0xB3, 0x97,
      0x88, 0x2B, 0x5A, 0xB2, 0xA5, 0x1B, 0xB1, 0xB0, 0x69, 0x96, 0x4A, 0xA4,
      0x78, 0x87, 0x3A, 0xA3, 0x59, 0x95, 0x2A, 0xA2, 0x1A, 0xA1, 0x0A, 0xA0,
      0x68, 0x86, 0x49, 0x94, 0x39, 0x93, 0x77, 0x09, 0x58, 0x85, 0x29, 0x67,
      0x76, 0x92, 0x91, 0x19, 0x90, 0x48, 0x84, 0x57, 0x75, 0x38, 0x83, 0x66,
      0x47, 0x28, 0x82, 0x18, 0x81, 0x74, 0x08, 0x80, 0x56, 0x65, 0x37, 0x73,
      0x46, 0x27, 0x72, 0x64, 0x17, 0x55, 0x71, 0x07, 0x70, 0x36, 0x63, 0x45,
      0x54, 0x26, 0x62, 0x16, 0x06, 0x60, 0x35, 0x61, 0x53, 0x44, 0x25, 0x52,
      0x15, 0x51, 0x05, 0x50, 0x34, 0x43, 0x24, 0x42, 0x33, 0x41, 0x14, 0x04,
      0x23, 0x32, 0x40, 0x03, 0x13, 0x31, 0x30, 0x22, 0x12, 0x21, 0x02, 0x20,
      0x11, 0x01, 0x10, 0x00,
      0xEF, 0xFE, 0xDF, 0xFD, 0xCF, 0xFC, 0xBF, 0xFB, 0xAF, 0xFA, 0x9F, 0xF9,
      0xF8, 0x8F, 0x7F, 0xF7, 0x6F, 0xF6, 0xFF, 0x5F, 0xF5, 0x4F, 0xF4, 0xF3,
      0xF0, 0x3F, 0xCE, 0xEC, 0xDD, 0xDE, 0xE9, 0xEA, 0xD9, 0xEE, 0xED, 0xEB,
      0xBE, 0xCD, 0xDC, 0xDB, 0xAE, 0xCC, 0xAD, 0xDA, 0x7E, 0xAC, 0xCA, 0xC9,
      0x7D, 0x5E, 0xBD, 0xF2, 0x2F, 0x0F, 0x1F, 0xF1, 0x9E, 0xBC, 0xCB, 0x8E,
      0xE8, 0x9D, 0xE7, 0xBB, 0x8D, 0xD8, 0x6E, 0xE6, 0x9C, 0xAB, 0xBA, 0xE5,
      0xD7, 0x4E, 0xE4, 0x8C, 0xC8, 0x3E, 0x6D, 0xD6, 0x9B, 0xB9, 0xAA, 0xE1,
      0xD4, 0xB8, 0xA9, 0x7B, 0xB7, 0xD0, 0xE3, 0x0E, 0xE0, 0x5D, 0xD5, 0x7C,
      0xC7, 0x4D, 0x8B, 0x9A, 0x6C, 0xC6, 0x3D, 0x5C, 0xC5, 0x0D, 0x8A, 0xA8,
      0x99, 0x4C, 0xB6, 0x7A, 0x3C, 0x5B, 0x89, 0x1C, 0xC0, 0x98, 0x79, 0xE2,
      0x2E, 0x1E, 0xD3, 0x2D, 0xD2, 0xD1, 0x3B, 0x97, 0x88, 0x1D, 0xC4, 0x6B,
      0xC3, 0xA7, 0x2C, 0xC2, 0xB5, 0xC1, 0x0C, 0x4B, 0xB4, 0x6A, 0xA6, 0xB3,
      0x5A, 0xA5, 0x2B, 0xB2, 0x1B, 0xB1, 0x0B, 0xB0, 0x69, 0x96, 0x4A, 0xA4,
      0x78, 0x87, 0xA3, 0x3A, 0x59, 0x2A, 0x95, 0x68, 0xA1, 0x86, 0x77, 0x94,
      0x49, 0x57, 0x67, 0xA2, 0x1A, 0x0A, 0xA0, 0x39, 0x93, 0x58, 0x85, 0x29,
      0x92, 0x76, 0x09, 0x19, 0x91, 0x90, 0x48, 0x84, 0x75, 0x38, 0x83, 0x66,
      0x28, 0x82, 0x47, 0x74, 0x18, 0x81, 0x80, 0x08, 0x56, 0x37, 0x73, 0x65,
      0x46, 0x27, 0x72, 0x64, 0x55, 0x07, 0x17, 0x71, 0x70, 0x36, 0x63, 0x45,
      0x54, 0x26, 0x62, 0x16, 0x61, 0x06, 0x60, 0x53, 0x35, 0x44, 0x25, 0x52,
      0x51, 0x15, 0x05, 0x34, 0x43, 0x50, 0x24, 0x42, 0x33, 0x14, 0x41, 0x04,
      0x40, 0x23, 0x32, 0x13, 0x31, 0x03, 0x30, 0x22, 0x12, 0x21, 0x02, 0x20,
      0x11, 0x01, 0x10, 0x00,
      0xEF, 0xFE, 0xDF, 0xFD, 0xCF, 0xFC, 0xBF, 0xFB, 0xFA, 0xAF, 0x9F, 0xF9,
      0xF8, 0x8F, 0x7F, 0xF7, 0x6F, 0xF6, 0x5F, 0xF5, 0x4F, 0xF4, 0x3F, 0xF3,
      0x2F, 0xF2, 0xF1, 0x1F, 0xF0, 0x0F, 0xEE, 0xDE, 0xED, 0xCE, 0xEC, 0xDD,
      0xBE, 0xEB, 0xCD, 0xDC, 0xAE, 0xEA, 0xBD, 0xDB, 0xCC, 0x9E, 0xE9, 0xAD,
      0xDA, 0xBC, 0xCB, 0x8E, 0xE8, 0x9D, 0xD9, 0x7E, 0xE7, 0xAC, 0xFF, 0xCA,
      0xBB, 0x8D, 0xD8, 0x0E, 0xE0, 0x0D, 0xE6, 0x6E, 0x9C, 0xC9, 0x5E, 0xBA,
      0xE5, 0xAB, 0x7D, 0xD7, 0xE4, 0x8C, 0xC8, 0x4E, 0x2E, 0x3E, 0x6D, 0xD6,
      0xE3, 0x9B, 0xB9, 0xAA, 0xE2, 0x1E, 0xE1, 0x5D, 0xD5, 0x7C, 0xC7, 0x4D,
      0x8B, 0xB8, 0xD4, 0x9A, 0xA9, 0x6C, 0xC6, 0x3D, 0xD3, 0x2D, 0xD2, 0x1D,
      0x7B, 0xB7, 0xD1, 0x5C, 0xC5, 0x8A, 0xA8, 0x99, 0x4C, 0xC4, 0x6B, 0xB6,
      0xD0, 0x0C, 0x3C, 0xC3, 0x7A, 0xA7, 0x2C, 0xC2, 0x5B, 0xB5, 0x1C, 0x89,
      0x98, 0xC1, 0x4B, 0xC0, 0x0B, 0x3B, 0xB0, 0x0A, 0x1A, 0xB4, 0x6A, 0xA6,
      0x79, 0x97, 0xA0, 0x09, 0x90, 0xB3, 0x88, 0x2B, 0x5A, 0xB2, 0xA5, 0x1B,
      0xB1, 0x69, 0x96, 0xA4, 0x4A, 0x78, 0x87, 0x3A, 0xA3, 0x59, 0x95, 0x2A,
      0xA2, 0xA1, 0x68, 0x86, 0x77, 0x49, 0x94, 0x39, 0x93, 0x58, 0x85, 0x29,
      0x67, 0x76, 0x92, 0x19, 0x91, 0x48, 0x84, 0x57, 0x75, 0x38, 0x83, 0x66,
      0x28, 0x82, 0x18, 0x47, 0x74, 0x81, 0x08, 0x80, 0x56, 0x65, 0x17, 0x07,
      0x70, 0x73, 0x37, 0x27, 0x72, 0x46, 0x64, 0x55, 0x71, 0x36, 0x63, 0x45,
      0x54, 0x26, 0x62, 0x16, 0x61, 0x06, 0x60, 0x35, 0x53, 0x44, 0x25, 0x52,
      0x15, 0x05, 0x50, 0x51, 0x34, 0x43, 0x24, 0x42, 0x33, 0x14, 0x41, 0x04,
      0x40, 0x23, 0x32, 0x13, 0x31, 0x03, 0x30, 0x22, 0x12, 0x21, 0x02, 0x20,
      0x11, 0x01, 0x10, 0x00,
    };

    private static readonly int[] HuffSizes = { 4, 9, 9, 16, 16, 36, 36, 36, 64, 64, 64, 256, 256, 256, 256 };

    private static readonly byte[,] QuadCodes =
    {
      { 1, 5, 4, 5, 6, 5, 4, 4, 7, 3, 6, 0, 7, 2, 3, 1 },
      { 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0 },
    };
    private static readonly byte[,] QuadBits =
    {
      { 1, 4, 4, 5, 4, 6, 5, 6, 4, 5, 5, 6, 5, 6, 6, 6 },
      { 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4 },
    };

    private static readonly int[] EnWindow =
    {
      0, -1, -1, -1, -1, -1, -1, -2, -2, -2, -2, -3, -3, -4, -4, -5,
      -5, -6, -7, -7, -8, -9, -10, -11, -13, -14, -16, -17, -19, -21, -24, -26,
      -29, -31, -35, -38, -41, -45, -49, -53, -58, -63, -68, -73, -79, -85, -91, -97,
      -104, -111, -117, -125, -132, -139, -147, -154, -161, -169, -176, -183, -190, -196, -202, -208,
      213, 218, 222, 225, 227, 228, 228, 227, 224, 221, 215, 208, 200, 189, 177, 163,
      146, 127, 106, 83, 57, 29, -2, -36, -72, -111, -153, -197, -244, -294, -347, -401,
      -459, -519, -581, -645, -711, -779, -848, -919, -991, -1064, -1137, -1210, -1283, -1356, -1428, -1498,
      -1567, -1634, -1698, -1759, -1817, -1870, -1919, -1962, -2001, -2032, -2057, -2075, -2085, -2087, -2080, -2063,
      2037, 2000, 1952, 1893, 1822, 1739, 1644, 1535, 1414, 1280, 1131, 970, 794, 605, 402, 185,
      -45, -288, -545, -814, -1095, -1388, -1692, -2006, -2330, -2663, -3004, -3351, -3705, -4063, -4425, -4788,
      -5153, -5517, -5879, -6237, -6589, -6935, -7271, -7597, -7910, -8209, -8491, -8755, -8998, -9219, -9416, -9585,
      -9727, -9838, -9916, -9959, -9966, -9935, -9863, -9750, -9592, -9389, -9139, -8840, -8492, -8092, -7640, -7134,
      6574, 5959, 5288, 4561, 3776, 2935, 2037, 1082, 70, -998, -2122, -3300, -4533, -5818, -7154, -8540,
      -9975, -11455, -12980, -14548, -16155, -17799, -19478, -21189, -22929, -24694, -26482, -28289, -30112, -31947, -33791, -35640,
      -37489, -39336, -41176, -43006, -44821, -46617, -48390, -50137, -51853, -53534, -55178, -56778, -58333, -59838, -61289, -62684,
      -64019, -65290, -66494, -67629, -68692, -69679, -70590, -71420, -72169, -72835, -73415, -73908, -74313, -74630, -74856, -74992,
      75038,
    };

    private static readonly float[,] IsTable =
    {
      { 0.000000000000000000e+00f, 2.113248705863952637e-01f, 3.660253882408142090e-01f, 5.000000000000000000e-01f,
        6.339746117591857910e-01f, 7.886751294136047363e-01f, 1.000000000000000000e+00f, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
      { 1.000000000000000000e+00f, 7.886751294136047363e-01f, 6.339746117591857910e-01f, 5.000000000000000000e-01f,
        3.660253882408142090e-01f, 2.113248705863952637e-01f, 0.000000000000000000e+00f, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
    };

    private static readonly float[,] CsaTable =
    {
      { 8.574929237365722656e-01f, -5.144957900047302246e-01f },
      { 8.817420005798339844e-01f, -4.717319905757904053e-01f },
      { 9.496286511421203613e-01f, -3.133774697780609131e-01f },
      { 9.833145737648010254e-01f, -1.819131970405578613e-01f },
      { 9.955177903175354004e-01f, -9.457419067621231079e-02f },
      { 9.991605877876281738e-01f, -4.096558317542076111e-02f },
      { 9.998992085456848145e-01f, -1.419856864959001541e-02f },
      { 9.999931454658508301e-01f, -3.699974622577428818e-03f },
    };

    // built once
    private static readonly Huffman[] BigValueTables = new Huffman[16];
    private static readonly Huffman[] QuadTables = new Huffman[2];
    private static readonly ushort[][] BandIndexLong = new ushort[9][];
    private static readonly float[,] ExpvalTable = new float[512, 16];
    private static readonly float[] ExpTable = new float[512];
    private static readonly float[,,] IsTableLsf = new float[2, 2, 16];
    private static readonly float[][] MdctWin = new float[8][];
    private static readonly float[] SynthWindow = new float[512 + 256];
    private static readonly double[] Exp2Lut = { 1.0, 1.18920711500272106672, Math.Sqrt(2), 1.68179283050742908606 };

    static Mp3Decoder()
    {
      int at = 0;
      for (int i = 0; i < 15; i++)
      {
        int n = HuffSizes[i];
        var symbols = new int[n];
        for (int j = 0; j < n; j++)
        {
          int high = HuffSymbols[at + j] & 0xF0, low = HuffSymbols[at + j] & 0xF;
          symbols[j] = high << 1 | ((high != 0 && low != 0) ? 16 : 0) | low;
        }
        BigValueTables[i + 1] = Huffman.FromLengths(new ArraySegment<byte>(HuffLens, at, n), symbols);
        at += n;
      }
      for (int i = 0; i < 2; i++)
      {
        var codes = new int[16];
        var lens = new int[16];
        for (int j = 0; j < 16; j++) { codes[j] = QuadCodes[i, j]; lens[j] = QuadBits[i, j]; }
        QuadTables[i] = Huffman.FromCodes(codes, lens);
      }
      for (int i = 0; i < 9; i++)
      {
        BandIndexLong[i] = new ushort[23];
        int k = 0;
        for (int j = 0; j < 22; j++) { BandIndexLong[i][j] = (ushort)k; k += BandSizeLong[i][j] >> 1; }
        BandIndexLong[i][22] = (ushort)k;
      }
      // mpegaudio_tableinit: value^(4/3) * 2^(exponent / 4) / IMDCT_SCALAR, scaled by 2^-72
      double exp2Base = Math.Pow(2, -72);
      for (int exponent = 0; exponent < 512; exponent++)
      {
        if (exponent != 0 && (exponent & 3) == 0) exp2Base *= 2;
        double exp2Val = exp2Base * Exp2Lut[exponent & 3] / ImdctScalar;
        for (int value = 0; value < 16; value++) ExpvalTable[exponent, value] = (float)(value * Math.Cbrt(value) * exp2Val);
        ExpTable[exponent] = ExpvalTable[exponent, 1];
      }
      for (int i = 0; i < 16; i++)
        for (int j = 0; j < 2; j++)
        {
          int e = -(j + 1) * ((i + 1) >> 1);
          double f = Math.Pow(2, e / 4.0);
          int k = i & 1;
          IsTableLsf[j, k ^ 1, i] = (float)f;
          IsTableLsf[j, k, i] = 1.0f;
        }
      // mdct windows (mpadsp_init_tabs), the last imdct stage merged in
      for (int j = 0; j < 8; j++) MdctWin[j] = new float[MdctBufSize];
      for (int i = 0; i < 36; i++)
        for (int j = 0; j < 4; j++)
        {
          if (j == 2 && i % 3 != 1) continue;
          double d = Math.Sin(Math.PI * (i + 0.5) / 36.0);
          if (j == 1)
          {
            if (i >= 30) d = 0;
            else if (i >= 24) d = Math.Sin(Math.PI * (i - 18 + 0.5) / 12.0);
            else if (i >= 18) d = 1;
          }
          else if (j == 3)
          {
            if (i < 6) d = 0;
            else if (i < 12) d = Math.Sin(Math.PI * (i - 6 + 0.5) / 12.0);
            else if (i < 18) d = 1;
          }
          d *= 0.5 * ImdctScalar / Math.Cos(Math.PI * (2 * i + 19) / 72);
          if (j == 2) MdctWin[j][i / 3] = (float)(d / 32);
          else MdctWin[j][i < 18 ? i : i + (MdctBufSize / 2 - 18)] = (float)(d / 32);
        }
      for (int j = 0; j < 4; j++)
        for (int i = 0; i < MdctBufSize; i += 2)
        {
          MdctWin[j + 4][i] = MdctWin[j][i];
          MdctWin[j + 4][i + 1] = -MdctWin[j][i + 1];
        }
      // synthesis window (mpa_synth_init, float)
      for (int i = 0; i < 257; i++)
      {
        float v = (float)(EnWindow[i] * (1.0 / (1L << (16 + 23))));
        SynthWindow[i] = v;
        if ((i & 63) != 0) v = -v;
        if (i != 0) SynthWindow[512 - i] = v;
      }
      for (int i = 0; i < 8; i++)
        for (int j = 0; j < 16; j++)
          SynthWindow[512 + 16 * i + j] = SynthWindow[64 * i + 32 - j];
      for (int i = 0; i < 8; i++)
        for (int j = 0; j < 16; j++)
          SynthWindow[512 + 128 + 16 * i + j] = SynthWindow[64 * i + 48 - j];
    }

    // ── state ─────────────────────────────────────────────────────────

    private sealed class Granule
    {
      public int Scfsi, Part23Length, BigValues, GlobalGain, ScalefacCompress, BlockType, SwitchPoint;
      public readonly int[] TableSelect = new int[3], SubblockGain = new int[3], RegionSize = new int[3];
      public int ScalefacScale, Count1TableSelect, Preflag, ShortStart, LongEnd;
      public readonly byte[] ScaleFactors = new byte[40];
      public readonly float[] SbHybrid = new float[SbLimit * 18];
    }

    private readonly Granule[,] _granules = { { new(), new() }, { new(), new() } };
    private readonly float[][] _synthBuf = { new float[1024], new float[1024] };
    private readonly int[] _synthOffset = new int[2];
    private readonly float[][] _sbSamples = { new float[36 * SbLimit], new float[36 * SbLimit] };
    private readonly float[][] _mdctBuf = { new float[SbLimit * 18], new float[SbLimit * 18] };
    private readonly short[] _exponents = new short[576];
    private byte[] _reservoir = new byte[4096];
    private int _reservoirLength;

    // ── public decoding ───────────────────────────────────────────────

    /// <summary>
    /// Decodes every frame in <paramref name="data"/> (zero bytes between frames are skipped, anything else
    /// is searched past to the next frame header) and appends interleaved float samples to <paramref name="output"/>.
    /// Returns the frames decoded. <paramref name="maxSamples"/> &gt; 0 stops after that many samples per channel.
    /// </summary>
    public int DecodeAll(ReadOnlySpan<byte> data, List<float> output, long maxSamples = 0)
    {
      int frames = 0, pos = 0;
      long produced = 0;
      var pcm = new float[1152 * 2];
      while (pos + 4 <= data.Length)
      {
        if (data[pos] == 0) { pos++; continue; }
        uint header = (uint)(data[pos] << 24 | data[pos + 1] << 16 | data[pos + 2] << 8 | data[pos + 3]);
        if (!DecodeHeader(header) || _frameSize < 4 || pos + _frameSize > data.Length) { pos++; continue; }
        int n = DecodeFrame(data.Slice(pos, _frameSize), pcm);
        pos += _frameSize;
        if (n <= 0) continue;
        frames++;
        int take = n;
        if (maxSamples > 0 && produced + take > maxSamples) take = (int)(maxSamples - produced);
        for (int i = 0; i < take * _channels; i++) output.Add(pcm[i]);
        produced += take;
        if (maxSamples > 0 && produced >= maxSamples) break;
      }
      return frames;
    }

    /// <summary>Decodes one frame (header included); writes interleaved samples, returns samples per channel.</summary>
    private int DecodeFrame(ReadOnlySpan<byte> frame, float[] pcm)
    {
      var gb = new BitReader(frame, 4);
      if (_errorProtection != 0) gb.Skip(16);
      int nbFrames = DecodeLayer3(ref gb, frame);
      if (nbFrames <= 0) return 0;
      for (int ch = 0; ch < _channels; ch++)
        for (int i = 0; i < nbFrames; i++)
          SynthFilter(ch, pcm, i * 32 * _channels + ch, _channels, i * SbLimit);
      return nbFrames * 32;
    }

    // ── layer III ─────────────────────────────────────────────────────

    private int DecodeLayer3(ref BitReader gb, ReadOnlySpan<byte> frame)
    {
      int nbGranules, mainDataBegin;
      if (_lsf != 0)
      {
        mainDataBegin = gb.Read(8);
        gb.Skip(_channels);
        nbGranules = 1;
      }
      else
      {
        mainDataBegin = gb.Read(9);
        gb.Skip(_channels == 2 ? 3 : 5);
        nbGranules = 2;
        for (int ch = 0; ch < _channels; ch++)
        {
          _granules[ch, 0].Scfsi = 0;
          _granules[ch, 1].Scfsi = gb.Read(4);
        }
      }

      for (int gr = 0; gr < nbGranules; gr++)
        for (int ch = 0; ch < _channels; ch++)
        {
          var g = _granules[ch, gr];
          g.Part23Length = gb.Read(12);
          g.BigValues = gb.Read(9);
          if (g.BigValues > 288) return -1;
          g.GlobalGain = gb.Read(8);
          if ((_modeExt & 3) == 2) g.GlobalGain -= 2; // MS stereo only: the 1/sqrt(2) renormalization
          g.ScalefacCompress = gb.Read(_lsf != 0 ? 9 : 4);
          if (gb.Read(1) != 0)
          {
            g.BlockType = gb.Read(2);
            if (g.BlockType == 0) return -1;
            g.SwitchPoint = gb.Read(1);
            for (int i = 0; i < 2; i++) g.TableSelect[i] = gb.Read(5);
            for (int i = 0; i < 3; i++) g.SubblockGain[i] = gb.Read(3);
            // init_short_region
            g.RegionSize[0] = g.BlockType == 2 ? (_sampleRateIndex != 8 ? 18 : 36) : (_sampleRateIndex <= 2 ? 18 : _sampleRateIndex != 8 ? 27 : 54);
            g.RegionSize[1] = 576 / 2;
          }
          else
          {
            g.BlockType = 0;
            g.SwitchPoint = 0;
            for (int i = 0; i < 3; i++) g.TableSelect[i] = gb.Read(5);
            int ra1 = gb.Read(4), ra2 = gb.Read(3);
            g.RegionSize[0] = BandIndexLong[_sampleRateIndex][ra1 + 1];
            g.RegionSize[1] = BandIndexLong[_sampleRateIndex][Math.Min(ra1 + ra2 + 2, 22)];
          }
          // region_offset2size
          g.RegionSize[2] = 576 / 2;
          for (int i = 0, j = 0; i < 3; i++)
          {
            int k = Math.Min(g.RegionSize[i], g.BigValues);
            g.RegionSize[i] = k - j;
            j = k;
          }
          // compute_band_indexes
          if (g.BlockType == 2)
          {
            if (g.SwitchPoint != 0) { g.LongEnd = _sampleRateIndex <= 2 ? 8 : 6; g.ShortStart = 3; }
            else { g.LongEnd = 0; g.ShortStart = 0; }
          }
          else { g.ShortStart = 13; g.LongEnd = 22; }
          g.Preflag = _lsf == 0 ? gb.Read(1) : 0;
          g.ScalefacScale = gb.Read(1);
          g.Count1TableSelect = gb.Read(1);
        }

      // The main data: what is left of this frame after the side info, after the reservoir of the frames before.
      int sideEnd = gb.Position >> 3;
      int available = _reservoirLength;
      Append(frame.Slice(sideEnd));
      int startGranule = 0;
      int mainStart = available - mainDataBegin;
      if (mainStart < 0)
      {
        // Not enough of the earlier frames (the stream's first frames): the granules that need them stay silent.
        for (int ch = 0; ch < _channels; ch++)
          for (int gr = 0; gr < nbGranules; gr++)
          {
            Array.Clear(_granules[ch, gr].SbHybrid);
            ComputeImdct(_granules[ch, gr], ch, 18 * gr * SbLimit);
          }
        TrimReservoir();
        return nbGranules * 18;
      }

      var md = new BitReader(new ReadOnlySpan<byte>(_reservoir, 0, _reservoirLength), mainStart);
      for (int gr = startGranule; gr < nbGranules; gr++)
      {
        for (int ch = 0; ch < _channels; ch++)
        {
          var g = _granules[ch, gr];
          int bitsPos = md.Position;
          if (_lsf == 0) ReadScaleFactorsMpeg1(ref md, g, ch);
          else ReadScaleFactorsLsf(ref md, g, ch);
          ExponentsFromScaleFactors(g);
          HuffmanDecode(ref md, g, bitsPos + g.Part23Length);
        }
        if (_mode == 1) ComputeStereo(_granules[0, gr], _granules[1, gr]);
        for (int ch = 0; ch < _channels; ch++)
        {
          var g = _granules[ch, gr];
          ReorderBlock(g);
          ComputeAntialias(g);
          ComputeImdct(g, ch, 18 * gr * SbLimit);
        }
      }
      TrimReservoir();
      return nbGranules * 18;
    }

    private void Append(ReadOnlySpan<byte> bytes)
    {
      if (_reservoirLength + bytes.Length + 8 > _reservoir.Length) Array.Resize(ref _reservoir, (_reservoirLength + bytes.Length + 8) * 2);
      bytes.CopyTo(_reservoir.AsSpan(_reservoirLength));
      _reservoirLength += bytes.Length;
      // zero padding after the end, read by the bit reader's look-ahead
      _reservoir.AsSpan(_reservoirLength, 8).Clear();
    }

    private void TrimReservoir()
    {
      // main_data_begin reaches back at most 511 bytes
      const int Keep = 512;
      if (_reservoirLength <= Keep) return;
      Buffer.BlockCopy(_reservoir, _reservoirLength - Keep, _reservoir, 0, Keep);
      _reservoirLength = Keep;
    }

    private void ReadScaleFactorsMpeg1(ref BitReader gb, Granule g, int ch)
    {
      int slen1 = SlenTable[0, g.ScalefacCompress], slen2 = SlenTable[1, g.ScalefacCompress];
      int j = 0;
      if (g.BlockType == 2)
      {
        int n = g.SwitchPoint != 0 ? 17 : 18;
        for (int i = 0; i < n; i++) g.ScaleFactors[j++] = (byte)(slen1 != 0 ? gb.Read(slen1) : 0);
        for (int i = 0; i < 18; i++) g.ScaleFactors[j++] = (byte)(slen2 != 0 ? gb.Read(slen2) : 0);
        for (int i = 0; i < 3; i++) g.ScaleFactors[j++] = 0;
      }
      else
      {
        var sc = _granules[ch, 0].ScaleFactors;
        for (int k = 0; k < 4; k++)
        {
          int n = k == 0 ? 6 : 5;
          if ((g.Scfsi & (0x8 >> k)) == 0)
          {
            int slen = k < 2 ? slen1 : slen2;
            for (int i = 0; i < n; i++) g.ScaleFactors[j++] = (byte)(slen != 0 ? gb.Read(slen) : 0);
          }
          else
          {
            for (int i = 0; i < n; i++) { g.ScaleFactors[j] = sc[j]; j++; }
          }
        }
        g.ScaleFactors[j++] = 0;
      }
    }

    private void ReadScaleFactorsLsf(ref BitReader gb, Granule g, int ch)
    {
      int tindex = g.BlockType == 2 ? (g.SwitchPoint != 0 ? 2 : 1) : 0, tindex2;
      Span<int> slen = stackalloc int[4];
      int sf = g.ScalefacCompress;
      if ((_modeExt & 1) != 0 && ch == 1)
      {
        sf >>= 1;
        if (sf < 180) { LsfExpand(slen, sf, 6, 6, 0); tindex2 = 3; }
        else if (sf < 244) { LsfExpand(slen, sf - 180, 4, 4, 0); tindex2 = 4; }
        else { LsfExpand(slen, sf - 244, 3, 0, 0); tindex2 = 5; }
      }
      else
      {
        if (sf < 400) { LsfExpand(slen, sf, 5, 4, 4); tindex2 = 0; }
        else if (sf < 500) { LsfExpand(slen, sf - 400, 5, 4, 0); tindex2 = 1; }
        else { LsfExpand(slen, sf - 500, 3, 0, 0); tindex2 = 2; g.Preflag = 1; }
      }
      int j = 0;
      for (int k = 0; k < 4; k++)
      {
        int n = LsfNsfTable[tindex2, tindex, k], sl = slen[k];
        for (int i = 0; i < n; i++) g.ScaleFactors[j++] = (byte)(sl != 0 ? gb.Read(sl) : 0);
      }
      for (; j < 40; j++) g.ScaleFactors[j] = 0;
    }

    private static void LsfExpand(Span<int> slen, int sf, int n1, int n2, int n3)
    {
      Split(ref slen[3], ref sf, n3);
      Split(ref slen[2], ref sf, n2);
      Split(ref slen[1], ref sf, n1);
      slen[0] = sf;
    }

    private static void Split(ref int dst, ref int sf, int n)
    {
      switch (n)
      {
        case 3: { int m = (sf * 171) >> 9; dst = sf - 3 * m; sf = m; break; }
        case 4: dst = sf & 3; sf >>= 2; break;
        case 5: { int m = (sf * 205) >> 10; dst = sf - 5 * m; sf = m; break; }
        case 6: { int m = (sf * 171) >> 10; dst = sf - 6 * m; sf = m; break; }
        default: dst = 0; break;
      }
    }

    private void ExponentsFromScaleFactors(Granule g)
    {
      int gain = g.GlobalGain - 210, shift = g.ScalefacScale + 1, e = 0;
      var bstab = BandSizeLong[_sampleRateIndex];
      var pretab = Pretab[g.Preflag];
      for (int i = 0; i < g.LongEnd; i++)
      {
        int v0 = gain - ((g.ScaleFactors[i] + pretab[i]) << shift) + 400;
        for (int j = bstab[i]; j > 0; j--) _exponents[e++] = (short)v0;
      }
      if (g.ShortStart < 13)
      {
        var bs = BandSizeShort[_sampleRateIndex];
        int g0 = gain - (g.SubblockGain[0] << 3), g1 = gain - (g.SubblockGain[1] << 3), g2 = gain - (g.SubblockGain[2] << 3);
        int k = g.LongEnd;
        for (int i = g.ShortStart; i < 13; i++)
        {
          int len = bs[i];
          for (int l = 0; l < 3; l++)
          {
            int v0 = (l == 0 ? g0 : l == 1 ? g1 : g2) - (g.ScaleFactors[k++] << shift) + 400;
            for (int j = len; j > 0; j--) _exponents[e++] = (short)v0;
          }
        }
      }
    }

    /// <summary>value^(4/3) * 2^(exponent/4) on the scale of the expval table (FFmpeg's l3_unscale, in float).</summary>
    private static float L3Unscale(int value, int exponent) =>
      (float)(value * Math.Cbrt(value) / ImdctScalar * Exp2Lut[exponent & 3] * Math.Pow(2, (exponent >> 2) - 72));

    private static int ExponentIndex(int exponent) => exponent < 0 ? 0 : exponent > 511 ? 511 : exponent;

    private void HuffmanDecode(ref BitReader gb, Granule g, int endPos)
    {
      var hy = g.SbHybrid;
      int sIndex = 0;
      for (int i = 0; i < 3; i++)
      {
        int j = g.RegionSize[i];
        if (j == 0) continue;
        int k = g.TableSelect[i];
        int l = HuffData[k, 0], linbits = HuffData[k, 1];
        if (l == 0)
        {
          Array.Clear(hy, sIndex, 2 * j);
          sIndex += 2 * j;
          continue;
        }
        var table = BigValueTables[l];
        for (; j > 0; j--)
        {
          if (gb.Position >= endPos) break;
          int y = table.Decode(ref gb);
          if (y == 0)
          {
            hy[sIndex] = hy[sIndex + 1] = 0;
            sIndex += 2;
            continue;
          }
          int exponent = ExponentIndex(_exponents[sIndex]);
          if ((y & 16) != 0)
          {
            int x = y >> 5;
            y &= 0x0F;
            hy[sIndex] = x < 15 ? FlipSign(ref gb, ExpvalTable[exponent, x]) : Linbits(ref gb, x, linbits, exponent);
            hy[sIndex + 1] = y < 15 ? FlipSign(ref gb, ExpvalTable[exponent, y]) : Linbits(ref gb, y, linbits, exponent);
          }
          else
          {
            int x = y >> 5;
            y &= 0x0F;
            x += y;
            int at = sIndex + (y != 0 ? 1 : 0);
            hy[at] = x < 15 ? FlipSign(ref gb, ExpvalTable[exponent, x]) : Linbits(ref gb, x, linbits, exponent);
            hy[sIndex + (y != 0 ? 0 : 1)] = 0;
          }
          sIndex += 2;
        }
      }

      // count1 region: quadruples of -1, 0, 1
      var quad = QuadTables[g.Count1TableSelect];
      int lastPos = 0;
      while (sIndex <= 572)
      {
        int pos = gb.Position;
        if (pos >= endPos)
        {
          if (pos > endPos && lastPos != 0)
          {
            // some encoders get this part's size wrong: back into the data
            sIndex -= 4;
            gb.Position = lastPos;
          }
          break;
        }
        lastPos = pos;
        int code = quad.Decode(ref gb);
        hy[sIndex] = hy[sIndex + 1] = hy[sIndex + 2] = hy[sIndex + 3] = 0;
        while (code != 0)
        {
          int idx = code >= 8 ? 0 : code >= 4 ? 1 : code >= 2 ? 2 : 3;
          int p = sIndex + idx;
          code ^= 8 >> idx;
          hy[p] = FlipSign(ref gb, ExpTable[ExponentIndex(_exponents[p])]);
        }
        sIndex += 4;
      }
      if (sIndex < 0) sIndex = 0;
      Array.Clear(hy, sIndex, 576 - sIndex);
      gb.Position = endPos; // skip extension bits
    }

    private static float FlipSign(ref BitReader gb, float v) => gb.Read(1) != 0 ? -v : v;

    private static float Linbits(ref BitReader gb, int x, int linbits, int exponent)
    {
      x += linbits > 0 ? gb.Read(linbits) : 0;
      float v = L3Unscale(x, exponent);
      return gb.Read(1) != 0 ? -v : v;
    }

    private void ReorderBlock(Granule g)
    {
      if (g.BlockType != 2) return;
      var hy = g.SbHybrid;
      int ptr = g.SwitchPoint != 0 ? (_sampleRateIndex != 8 ? 36 : 72) : 0;
      Span<float> tmp = stackalloc float[576];
      var bs = BandSizeShort[_sampleRateIndex];
      for (int i = g.ShortStart; i < 13; i++)
      {
        int len = bs[i], ptr1 = ptr, dst = 0;
        for (int j = len; j > 0; j--)
        {
          tmp[dst++] = hy[ptr];
          tmp[dst++] = hy[ptr + len];
          tmp[dst++] = hy[ptr + 2 * len];
          ptr++;
        }
        ptr += 2 * len;
        tmp.Slice(0, len * 3).CopyTo(hy.AsSpan(ptr1));
      }
    }

    private void ComputeStereo(Granule g0, Granule g1)
    {
      const float Isqrt2 = 0.70710678118654752440f;
      var t0 = g0.SbHybrid;
      var t1 = g1.SbHybrid;
      if ((_modeExt & 1) != 0)
      {
        // intensity stereo
        bool lsfTables = _lsf != 0;
        int sfMax = lsfTables ? 16 : 7, isSet = g1.ScalefacCompress & 1;
        float V1(int sf) => lsfTables ? IsTableLsf[isSet, 0, sf] : IsTable[0, sf];
        float V2(int sf) => lsfTables ? IsTableLsf[isSet, 1, sf] : IsTable[1, sf];
        bool ms = (_modeExt & 2) != 0;
        int tab = 576;
        Span<bool> nonZeroShort = stackalloc bool[3];
        var bs = BandSizeShort[_sampleRateIndex];
        int k = (13 - g1.ShortStart) * 3 + g1.LongEnd - 3;
        for (int i = 12; i >= g1.ShortStart; i--)
        {
          if (i != 11) k -= 3; // the last band uses the previous scale factor
          int len = bs[i];
          for (int l = 2; l >= 0; l--)
          {
            tab -= len;
            bool found = nonZeroShort[l];
            if (!found)
            {
              for (int j = 0; j < len; j++)
                if (t1[tab + j] != 0) { nonZeroShort[l] = true; found = true; break; }
            }
            int sf = found ? 0 : g1.ScaleFactors[k + l];
            if (!found && sf < sfMax)
            {
              float v1 = V1(sf), v2 = V2(sf);
              for (int j = 0; j < len; j++) { float a = t0[tab + j]; t0[tab + j] = a * v1; t1[tab + j] = a * v2; }
            }
            else if (ms)
            {
              for (int j = 0; j < len; j++) { float a = t0[tab + j], b = t1[tab + j]; t0[tab + j] = (a + b) * Isqrt2; t1[tab + j] = (a - b) * Isqrt2; }
            }
          }
        }
        bool nonZero = nonZeroShort[0] || nonZeroShort[1] || nonZeroShort[2];
        var bl = BandSizeLong[_sampleRateIndex];
        for (int i = g1.LongEnd - 1; i >= 0; i--)
        {
          int len = bl[i];
          tab -= len;
          bool found = nonZero;
          if (!found)
          {
            for (int j = 0; j < len; j++)
              if (t1[tab + j] != 0) { nonZero = true; found = true; break; }
          }
          int sf = found ? 0 : g1.ScaleFactors[i == 21 ? 20 : i];
          if (!found && sf < sfMax)
          {
            float v1 = V1(sf), v2 = V2(sf);
            for (int j = 0; j < len; j++) { float a = t0[tab + j]; t0[tab + j] = a * v1; t1[tab + j] = a * v2; }
          }
          else if (ms)
          {
            for (int j = 0; j < len; j++) { float a = t0[tab + j], b = t1[tab + j]; t0[tab + j] = (a + b) * Isqrt2; t1[tab + j] = (a - b) * Isqrt2; }
          }
        }
      }
      else if ((_modeExt & 2) != 0)
      {
        // MS stereo only (the 1/sqrt(2) is in the global gain)
        for (int i = 0; i < 576; i++) { float a = t0[i], b = t1[i]; t0[i] = a + b; t1[i] = a - b; }
      }
    }

    private static void ComputeAntialias(Granule g)
    {
      int n;
      if (g.BlockType == 2)
      {
        if (g.SwitchPoint == 0) return;
        n = 1;
      }
      else n = SbLimit - 1;
      var hy = g.SbHybrid;
      int ptr = 18;
      for (int i = n; i > 0; i--)
      {
        for (int j = 0; j < 8; j++)
        {
          float a = hy[ptr - 1 - j], b = hy[ptr + j];
          hy[ptr - 1 - j] = a * CsaTable[j, 0] - b * CsaTable[j, 1];
          hy[ptr + j] = a * CsaTable[j, 1] + b * CsaTable[j, 0];
        }
        ptr += 18;
      }
    }

    private void ComputeImdct(Granule g, int ch, int outBase)
    {
      var hy = g.SbHybrid;
      var sb = _sbSamples[ch];
      var buf = _mdctBuf[ch];
      // the last non-zero block
      int ptr = 576;
      while (ptr >= 36)
      {
        ptr -= 6;
        if (hy[ptr] != 0 || hy[ptr + 1] != 0 || hy[ptr + 2] != 0 || hy[ptr + 3] != 0 || hy[ptr + 4] != 0 || hy[ptr + 5] != 0) break;
      }
      int sblimit = ptr / 18 + 1;
      int mdctLongEnd = g.BlockType == 2 ? (g.SwitchPoint != 0 ? 2 : 0) : sblimit;

      // imdct36_blocks
      int bufAt = 0;
      for (int j = 0; j < mdctLongEnd; j++)
      {
        int winIdx = g.SwitchPoint != 0 && j < 2 ? 0 : g.BlockType;
        Imdct36(sb, outBase + j, buf, bufAt, hy, j * 18, MdctWin[winIdx + ((j & 1) != 0 ? 4 : 0)]);
        bufAt += (j & 3) != 3 ? 1 : 72 - 3;
      }

      bufAt = 4 * 18 * (mdctLongEnd >> 2) + (mdctLongEnd & 3);
      int hyAt = 18 * mdctLongEnd;
      Span<float> out2 = stackalloc float[12];
      for (int j = mdctLongEnd; j < sblimit; j++)
      {
        var win = MdctWin[2 + ((j & 1) != 0 ? 4 : 0)];
        int o = outBase + j;
        for (int i = 0; i < 6; i++) { sb[o] = buf[bufAt + 4 * i]; o += SbLimit; }
        Imdct12(out2, hy, hyAt + 0);
        for (int i = 0; i < 6; i++)
        {
          sb[o] = out2[i] * win[i] + buf[bufAt + 4 * (i + 6)];
          buf[bufAt + 4 * (i + 12)] = out2[i + 6] * win[i + 6];
          o += SbLimit;
        }
        Imdct12(out2, hy, hyAt + 1);
        for (int i = 0; i < 6; i++)
        {
          sb[o] = out2[i] * win[i] + buf[bufAt + 4 * (i + 12)];
          buf[bufAt + 4 * i] = out2[i + 6] * win[i + 6];
          o += SbLimit;
        }
        Imdct12(out2, hy, hyAt + 2);
        for (int i = 0; i < 6; i++)
        {
          buf[bufAt + 4 * i] = out2[i] * win[i] + buf[bufAt + 4 * i];
          buf[bufAt + 4 * (i + 6)] = out2[i + 6] * win[i + 6];
          buf[bufAt + 4 * (i + 12)] = 0;
        }
        hyAt += 18;
        bufAt += (j & 3) != 3 ? 1 : 4 * 18 - 3;
      }
      // zero bands: only the overlap
      for (int j = sblimit; j < SbLimit; j++)
      {
        int o = outBase + j;
        for (int i = 0; i < 18; i++)
        {
          sb[o] = buf[bufAt + 4 * i];
          buf[bufAt + 4 * i] = 0;
          o += SbLimit;
        }
        bufAt += (j & 3) != 3 ? 1 : 4 * 18 - 3;
      }
    }

    private static void Imdct12(Span<float> o, float[] src, int at)
    {
      const float C3 = 0.86602540378443864676f / 2, C4 = 0.70710678118654752439f / 2, C5 = 0.51763809020504152469f / 2, C6 = 1.93185165257813657349f / 4;
      float in0 = src[at], in1 = src[at + 3] + src[at], in2 = src[at + 6] + src[at + 3], in3 = src[at + 9] + src[at + 6];
      float in4 = src[at + 12] + src[at + 9], in5 = src[at + 15] + src[at + 12];
      in5 += in3;
      in3 += in1;
      in2 = 2 * C3 * in2;
      in3 = 4 * C3 * in3;
      float t1 = in0 - in4, t2 = 2 * C4 * (in1 - in5);
      o[7] = o[10] = t1 + t2;
      o[1] = o[4] = t1 - t2;
      in0 += in4 * 0.5f;
      in4 = in0 + in2;
      in5 += 2 * in1;
      in1 = C5 * (in5 + in3);
      o[8] = o[9] = in4 + in1;
      o[2] = o[3] = in4 - in1;
      in0 -= in2;
      in5 = 2 * C6 * (in5 - in3);
      o[0] = o[5] = in0 - in5;
      o[6] = o[11] = in0 + in5;
    }

    private static readonly float[] Icos36 =
    {
      0.50190991877167369479f, 0.51763809020504152469f, 0.55168895948124587824f, 0.61038729438072803416f,
      0.70710678118654752439f, 0.87172339781054900991f, 1.18310079157624925896f, 1.93185165257813657349f,
      5.73685662283492756461f,
    };
    private static readonly float[] Icos36h =
    {
      0.50190991877167369479f / 2, 0.51763809020504152469f / 2, 0.55168895948124587824f / 2, 0.61038729438072803416f / 2,
      0.70710678118654752439f / 2, 0.87172339781054900991f / 2, 1.18310079157624925896f / 4, 1.93185165257813657349f / 4,
    };

    private static void Imdct36(float[] o, int oAt, float[] buf, int bAt, float[] inp, int iAt, float[] win)
    {
      const float C1 = 0.98480775301220805936f / 2, C2 = 0.93969262078590838405f / 2, C3 = 0.86602540378443864676f / 2,
                  C4 = 0.76604444311897803520f / 2, C5 = 0.64278760968653932632f / 2, C7 = 0.34202014332566873304f / 2,
                  C8 = 0.17364817766693034885f / 2;
      const int Half = MdctBufSize / 2;
      for (int i = 17; i >= 1; i--) inp[iAt + i] += inp[iAt + i - 1];
      for (int i = 17; i >= 3; i -= 2) inp[iAt + i] += inp[iAt + i - 2];
      Span<float> tmp = stackalloc float[18];
      for (int j = 0; j < 2; j++)
      {
        int a = iAt + j;
        float t2 = inp[a + 8] + inp[a + 16] - inp[a + 4];
        float t3 = inp[a] + inp[a + 12] * 0.5f;
        float t1 = inp[a] - inp[a + 12];
        tmp[j + 6] = t1 - t2 * 0.5f;
        tmp[j + 16] = t1 + t2;
        float t0 = 2 * C2 * (inp[a + 4] + inp[a + 8]);
        t1 = -2 * C8 * (inp[a + 8] - inp[a + 16]);
        t2 = -2 * C4 * (inp[a + 4] + inp[a + 16]);
        tmp[j + 10] = t3 - t0 - t2;
        tmp[j + 2] = t3 + t0 + t1;
        tmp[j + 14] = t3 + t2 - t1;
        tmp[j + 4] = -2 * C3 * (inp[a + 10] + inp[a + 14] - inp[a + 2]);
        t2 = 2 * C1 * (inp[a + 2] + inp[a + 10]);
        t3 = -2 * C7 * (inp[a + 10] - inp[a + 14]);
        t0 = 2 * C3 * inp[a + 6];
        t1 = -2 * C5 * (inp[a + 2] + inp[a + 14]);
        tmp[j + 0] = t2 + t3 + t0;
        tmp[j + 12] = t2 + t1 - t0;
        tmp[j + 8] = t3 - t1 - t0;
      }
      int ii = 0;
      for (int j = 0; j < 4; j++)
      {
        float t0 = tmp[ii], t1 = tmp[ii + 2];
        float s0 = t1 + t0, s2 = t1 - t0;
        float t2 = tmp[ii + 1], t3 = tmp[ii + 3];
        float s1 = 2 * Icos36h[j] * (t3 + t2);
        float s3 = Icos36[8 - j] * (t3 - t2);
        t0 = s0 + s1;
        t1 = s0 - s1;
        o[oAt + (9 + j) * SbLimit] = t1 * win[9 + j] + buf[bAt + 4 * (9 + j)];
        o[oAt + (8 - j) * SbLimit] = t1 * win[8 - j] + buf[bAt + 4 * (8 - j)];
        buf[bAt + 4 * (9 + j)] = t0 * win[Half + 9 + j];
        buf[bAt + 4 * (8 - j)] = t0 * win[Half + 8 - j];
        t0 = s2 + s3;
        t1 = s2 - s3;
        o[oAt + (9 + 8 - j) * SbLimit] = t1 * win[9 + 8 - j] + buf[bAt + 4 * (9 + 8 - j)];
        o[oAt + j * SbLimit] = t1 * win[j] + buf[bAt + 4 * j];
        buf[bAt + 4 * (9 + 8 - j)] = t0 * win[Half + 9 + 8 - j];
        buf[bAt + 4 * j] = t0 * win[Half + j];
        ii += 4;
      }
      {
        float s0 = tmp[16], s1 = 2 * Icos36h[4] * tmp[17];
        float t0 = s0 + s1, t1 = s0 - s1;
        o[oAt + 13 * SbLimit] = t1 * win[13] + buf[bAt + 4 * 13];
        o[oAt + 4 * SbLimit] = t1 * win[4] + buf[bAt + 4 * 4];
        buf[bAt + 4 * 13] = t0 * win[Half + 13];
        buf[bAt + 4 * 4] = t0 * win[Half + 4];
      }
    }

    // ── synthesis filter ──────────────────────────────────────────────

    private void SynthFilter(int ch, float[] samples, int sAt, int incr, int sbAt)
    {
      var synth = _synthBuf[ch];
      int offset = _synthOffset[ch];
      Dct32(synth, offset, _sbSamples[ch], sbAt);
      ApplyWindow(synth, offset, samples, sAt, incr);
      _synthOffset[ch] = (offset - 32) & 511;
    }

    private static void ApplyWindow(float[] synthBuf, int sb, float[] samples, int sAt, int incr)
    {
      var w0 = SynthWindow;
      // copy to avoid wrap
      Array.Copy(synthBuf, sb, synthBuf, sb + 512, 32);
      int samples2 = sAt + 31 * incr;
      int w = 0, w2 = 31;
      float sum = 0;
      int p = sb + 16;
      for (int k = 0; k < 8; k++) sum += w0[w + k * 64] * synthBuf[p + k * 64];
      p = sb + 48;
      for (int k = 0; k < 8; k++) sum -= w0[w + 32 + k * 64] * synthBuf[p + k * 64];
      samples[sAt] = sum;
      sum = 0;
      sAt += incr;
      w++;
      for (int j = 1; j < 16; j++)
      {
        float sum2 = 0;
        p = sb + 16 + j;
        for (int k = 0; k < 8; k++) { float t = synthBuf[p + k * 64]; sum += w0[w + k * 64] * t; sum2 -= w0[w2 + k * 64] * t; }
        p = sb + 48 - j;
        for (int k = 0; k < 8; k++) { float t = synthBuf[p + k * 64]; sum -= w0[w + 32 + k * 64] * t; sum2 -= w0[w2 + 32 + k * 64] * t; }
        samples[sAt] = sum;
        sum = 0;
        sAt += incr;
        sum += sum2;
        samples[samples2] = sum;
        sum = 0;
        samples2 -= incr;
        w++;
        w2--;
      }
      p = sb + 32;
      for (int k = 0; k < 8; k++) sum -= w0[w + 32 + k * 64] * synthBuf[p + k * 64];
      samples[sAt] = sum;
    }

    private static void Dct32(float[] o, int oAt, float[] t, int tAt)
    {
      const float COS0_0 = 0.50060299823519630134f / 2, COS0_1 = 0.50547095989754365998f / 2, COS0_2 = 0.51544730992262454697f / 2,
        COS0_3 = 0.53104259108978417447f / 2, COS0_4 = 0.55310389603444452782f / 2, COS0_5 = 0.58293496820613387367f / 2,
        COS0_6 = 0.62250412303566481615f / 2, COS0_7 = 0.67480834145500574602f / 2, COS0_8 = 0.74453627100229844977f / 2,
        COS0_9 = 0.83934964541552703873f / 2, COS0_10 = 0.97256823786196069369f / 2, COS0_11 = 1.16943993343288495515f / 4,
        COS0_12 = 1.48416461631416627724f / 4, COS0_13 = 2.05778100995341155085f / 8, COS0_14 = 3.40760841846871878570f / 8,
        COS0_15 = 10.19000812354805681150f / 32;
      const float COS1_0 = 0.50241928618815570551f / 2, COS1_1 = 0.52249861493968888062f / 2, COS1_2 = 0.56694403481635770368f / 2,
        COS1_3 = 0.64682178335999012954f / 2, COS1_4 = 0.78815462345125022473f / 2, COS1_5 = 1.06067768599034747134f / 4,
        COS1_6 = 1.72244709823833392782f / 4, COS1_7 = 5.10114861868916385802f / 16;
      const float COS2_0 = 0.50979557910415916894f / 2, COS2_1 = 0.60134488693504528054f / 2, COS2_2 = 0.89997622313641570463f / 2,
        COS2_3 = 2.56291544774150617881f / 8;
      const float COS3_0 = 0.54119610014619698439f / 2, COS3_1 = 1.30656296487637652785f / 4;
      const float COS4_0 = 0.70710678118654752440f / 2;

      Span<float> v = stackalloc float[32];
      void BF0(Span<float> v, int a, int b, float c, int s) { float x = t[tAt + a] + t[tAt + b], y = t[tAt + a] - t[tAt + b]; v[a] = x; v[b] = y * c * (1 << s); }
      static void BF(Span<float> v, int a, int b, float c, int s) { float x = v[a] + v[b], y = v[a] - v[b]; v[a] = x; v[b] = y * c * (1 << s); }
      static void BF1(Span<float> v, int a, int b, int c, int d) { BF(v, a, b, COS4_0, 1); BF(v, c, d, -COS4_0, 1); v[c] += v[d]; }
      static void BF2(Span<float> v, int a, int b, int c, int d) { BF(v, a, b, COS4_0, 1); BF(v, c, d, -COS4_0, 1); v[c] += v[d]; v[a] += v[c]; v[c] += v[b]; v[b] += v[d]; }

      BF0(v, 0, 31, COS0_0, 1); BF0(v, 15, 16, COS0_15, 5);
      BF(v, 0, 15, COS1_0, 1); BF(v, 16, 31, -COS1_0, 1);
      BF0(v, 7, 24, COS0_7, 1); BF0(v, 8, 23, COS0_8, 1);
      BF(v, 7, 8, COS1_7, 4); BF(v, 23, 24, -COS1_7, 4);
      BF(v, 0, 7, COS2_0, 1); BF(v, 8, 15, -COS2_0, 1); BF(v, 16, 23, COS2_0, 1); BF(v, 24, 31, -COS2_0, 1);
      BF0(v, 3, 28, COS0_3, 1); BF0(v, 12, 19, COS0_12, 2);
      BF(v, 3, 12, COS1_3, 1); BF(v, 19, 28, -COS1_3, 1);
      BF0(v, 4, 27, COS0_4, 1); BF0(v, 11, 20, COS0_11, 2);
      BF(v, 4, 11, COS1_4, 1); BF(v, 20, 27, -COS1_4, 1);
      BF(v, 3, 4, COS2_3, 3); BF(v, 11, 12, -COS2_3, 3); BF(v, 19, 20, COS2_3, 3); BF(v, 27, 28, -COS2_3, 3);
      BF(v, 0, 3, COS3_0, 1); BF(v, 4, 7, -COS3_0, 1); BF(v, 8, 11, COS3_0, 1); BF(v, 12, 15, -COS3_0, 1);
      BF(v, 16, 19, COS3_0, 1); BF(v, 20, 23, -COS3_0, 1); BF(v, 24, 27, COS3_0, 1); BF(v, 28, 31, -COS3_0, 1);

      BF0(v, 1, 30, COS0_1, 1); BF0(v, 14, 17, COS0_14, 3);
      BF(v, 1, 14, COS1_1, 1); BF(v, 17, 30, -COS1_1, 1);
      BF0(v, 6, 25, COS0_6, 1); BF0(v, 9, 22, COS0_9, 1);
      BF(v, 6, 9, COS1_6, 2); BF(v, 22, 25, -COS1_6, 2);
      BF(v, 1, 6, COS2_1, 1); BF(v, 9, 14, -COS2_1, 1); BF(v, 17, 22, COS2_1, 1); BF(v, 25, 30, -COS2_1, 1);
      BF0(v, 2, 29, COS0_2, 1); BF0(v, 13, 18, COS0_13, 3);
      BF(v, 2, 13, COS1_2, 1); BF(v, 18, 29, -COS1_2, 1);
      BF0(v, 5, 26, COS0_5, 1); BF0(v, 10, 21, COS0_10, 1);
      BF(v, 5, 10, COS1_5, 2); BF(v, 21, 26, -COS1_5, 2);
      BF(v, 2, 5, COS2_2, 1); BF(v, 10, 13, -COS2_2, 1); BF(v, 18, 21, COS2_2, 1); BF(v, 26, 29, -COS2_2, 1);
      BF(v, 1, 2, COS3_1, 2); BF(v, 5, 6, -COS3_1, 2); BF(v, 9, 10, COS3_1, 2); BF(v, 13, 14, -COS3_1, 2);
      BF(v, 17, 18, COS3_1, 2); BF(v, 21, 22, -COS3_1, 2); BF(v, 25, 26, COS3_1, 2); BF(v, 29, 30, -COS3_1, 2);

      BF1(v, 0, 1, 2, 3); BF2(v, 4, 5, 6, 7); BF1(v, 8, 9, 10, 11); BF2(v, 12, 13, 14, 15);
      BF1(v, 16, 17, 18, 19); BF2(v, 20, 21, 22, 23); BF1(v, 24, 25, 26, 27); BF2(v, 28, 29, 30, 31);

      v[8] += v[12]; v[12] += v[10]; v[10] += v[14]; v[14] += v[9]; v[9] += v[13]; v[13] += v[11]; v[11] += v[15];
      o[oAt + 0] = v[0]; o[oAt + 16] = v[1]; o[oAt + 8] = v[2]; o[oAt + 24] = v[3];
      o[oAt + 4] = v[4]; o[oAt + 20] = v[5]; o[oAt + 12] = v[6]; o[oAt + 28] = v[7];
      o[oAt + 2] = v[8]; o[oAt + 18] = v[9]; o[oAt + 10] = v[10]; o[oAt + 26] = v[11];
      o[oAt + 6] = v[12]; o[oAt + 22] = v[13]; o[oAt + 14] = v[14]; o[oAt + 30] = v[15];
      v[24] += v[28]; v[28] += v[26]; v[26] += v[30]; v[30] += v[25]; v[25] += v[29]; v[29] += v[27]; v[27] += v[31];
      o[oAt + 1] = v[16] + v[24]; o[oAt + 17] = v[17] + v[25]; o[oAt + 9] = v[18] + v[26]; o[oAt + 25] = v[19] + v[27];
      o[oAt + 5] = v[20] + v[28]; o[oAt + 21] = v[21] + v[29]; o[oAt + 13] = v[22] + v[30]; o[oAt + 29] = v[23] + v[31];
      o[oAt + 3] = v[24] + v[20]; o[oAt + 19] = v[25] + v[21]; o[oAt + 11] = v[26] + v[22]; o[oAt + 27] = v[27] + v[23];
      o[oAt + 7] = v[28] + v[18]; o[oAt + 23] = v[29] + v[19]; o[oAt + 15] = v[30] + v[17]; o[oAt + 31] = v[31];
    }

    // ── bits and Huffman codes ────────────────────────────────────────

    /// <summary>Reads bits most significant first; past the end it reads zeros.</summary>
    internal ref struct BitReader
    {
      private readonly ReadOnlySpan<byte> _data;
      public int Position;

      public BitReader(ReadOnlySpan<byte> data, int byteOffset) { _data = data; Position = byteOffset * 8; }

      public int Read(int n)
      {
        int v = (int)Peek(n);
        Position += n;
        return v;
      }

      public void Skip(int n) => Position += n;

      /// <summary>The next <paramref name="n"/> bits (1..25) without moving.</summary>
      public uint Peek(int n)
      {
        int byteAt = Position >> 3, shift = Position & 7;
        uint w = 0;
        for (int i = 0; i < 4; i++)
        {
          int b = byteAt + i;
          w = (w << 8) | (b >= 0 && b < _data.Length ? _data[b] : 0u);
        }
        return (w << shift) >> (32 - n);
      }
    }

    /// <summary>A prefix code: a direct table on the first bits, longer codes searched after it.</summary>
    internal sealed class Huffman
    {
      private const int TableBits = 9;
      private readonly short[] _table = new short[1 << TableBits]; // symbol | (length << 9); -1 = longer code
      private readonly (uint code, int length, int symbol)[] _long;

      private Huffman((uint code, int length, int symbol)[] entries)
      {
        Array.Fill(_table, (short)-1);
        var longer = new List<(uint, int, int)>();
        foreach (var (code, length, symbol) in entries)
        {
          if (length <= TableBits)
          {
            int first = (int)(code >> (32 - TableBits)), count = 1 << (TableBits - length);
            for (int i = 0; i < count; i++) _table[first + i] = (short)(symbol | (length << 9));
          }
          else longer.Add((code, length, symbol));
        }
        _long = longer.ToArray();
      }

      /// <summary>ff_vlc_init_from_lengths: codes are given out in the order of the list, each the previous one + 1 at its length.</summary>
      public static Huffman FromLengths(IReadOnlyList<byte> lengths, int[] symbols)
      {
        var entries = new List<(uint, int, int)>();
        ulong code = 0;
        for (int i = 0; i < lengths.Count; i++)
        {
          int len = lengths[i];
          entries.Add(((uint)code, len, symbols[i]));
          code += 1UL << (32 - len);
        }
        return new Huffman(entries.ToArray());
      }

      /// <summary>Codes given as values and lengths; the symbol is the index.</summary>
      public static Huffman FromCodes(int[] codes, int[] lengths)
      {
        var entries = new (uint, int, int)[codes.Length];
        for (int i = 0; i < codes.Length; i++) entries[i] = ((uint)codes[i] << (32 - lengths[i]), lengths[i], i);
        return new Huffman(entries);
      }

      public int Decode(ref BitReader gb)
      {
        short e = _table[gb.Peek(TableBits)];
        if (e >= 0)
        {
          gb.Position += e >> 9;
          return e & 0x1FF;
        }
        uint bits = gb.Peek(25) << 7;
        foreach (var (code, length, symbol) in _long)
        {
          if ((bits >> (32 - length)) == (code >> (32 - length)))
          {
            gb.Position += length;
            return symbol;
          }
        }
        gb.Position += 1; // not a code: move on
        return 0;
      }
    }
  }
}
