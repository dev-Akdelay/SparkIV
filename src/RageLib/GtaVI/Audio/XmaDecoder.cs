/**********************************************************************\

 RageLib - SparkIV
 XMA2 decoder (Windows Media Audio Pro in 2048-byte XMA packets), the Xbox build's AWC codec 5.
 Ported to C# by reditec, 2026-11-30.

 Ported to C# from FFmpeg's WMA Pro / XMA decoder (libavcodec: wmaprodec.c, wmaprodata.h,
 wma.c (ff_wma_get_large_val, ff_wma_run_level_decode); libavutil: float_dsp.c
 (vector_fmul_window), tx_template.c (the inverse MDCT's definition); FFmpeg n7.1).
 Copyright (c) 2007 Baptiste Coudurier, Benjamin Larsson, Ulion, (c) 2008 - 2011 Sascha Sommer,
 Benjamin Larsson, (c) 2016 Paul B Mahol and the FFmpeg developers. FFmpeg is licensed under
 the GNU LGPL 2.1 or later; as LGPL 2.1 section 3 allows, this port is distributed under the
 GNU GPL version 3 or later, like the rest of SparkIV. Ported: one XMA stream of one or two
 channels (what an AWC stream holds), with FFmpeg's XMA2 settings (512-sample frames, decode
 flags 0x10D6). The inverse MDCT is computed directly from its definition instead of FFmpeg's FFT.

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
using System.Numerics;

namespace RageLib.GtaVI.Audio
{
  /// <summary>Decodes the 2048-byte packets of one XMA2 stream (1 or 2 channels) to float samples.</summary>
  public sealed class XmaDecoder
  {
    public const int PacketSize = 2048;
    private const int MaxChannels = 2, MaxSubframes = 32, MaxBands = 29, BlockMinBits = 6, BlockMaxBits = 13;
    private const int BlockSizes = BlockMaxBits - BlockMinBits + 1;
    private const int SamplesPerFrame = 512, Log2FrameSize = 15, BitsPerSample = 16;
    private const int MaxNumSubframes = 4, SubframeLenBits = 2, MinSamplesPerSubframe = 128, NumPossibleBlockSizes = 3;
    private const bool MaxSubframeLenBit = true, LenPrefix = true, DynamicRangeCompression = true;
    private const int MaxFrameBytes = 32768;

    // ── tables (wmaprodata.h) ─────────────────────────────────────────

    private static readonly ushort[] CriticalFreq =
    {
      100, 200, 300, 400, 510, 630, 770, 920, 1080, 1270, 1480, 1720, 2000, 2320, 2700, 3150, 3700, 4400,
      5300, 6400, 7700, 9500, 12000, 15500, 20675, 28575, 41375, 63875,
    };

    // { symbol, length }
    private static readonly byte[] ScaleTable =
    {
      58, 5, 64, 6, 66, 7, 65, 7, 62, 5, 63, 6, 68, 9, 69, 10, 54, 15, 19, 19,
      20, 19, 21, 19, 22, 19, 23, 19, 24, 19, 25, 19, 26, 19, 27, 19, 28, 19, 29, 19,
      30, 19, 31, 19, 32, 19, 33, 19, 34, 19, 17, 19, 36, 19, 37, 19, 38, 19, 39, 19,
      40, 19, 41, 19, 42, 19, 43, 19, 44, 19, 45, 19, 46, 19, 47, 19, 48, 19, 49, 19,
      50, 19, 51, 19, 52, 19, 15, 19, 16, 19, 14, 19, 13, 19, 12, 19, 11, 19, 10, 19,
      0, 19, 9, 19, 8, 19, 7, 19, 6, 19, 5, 19, 4, 19, 55, 13, 70, 13, 3, 19,
      2, 19, 1, 19, 35, 19, 71, 19, 72, 19, 73, 19, 74, 19, 75, 19, 76, 19, 77, 19,
      78, 19, 79, 19, 80, 19, 81, 19, 82, 19, 83, 19, 84, 19, 85, 19, 86, 19, 87, 19,
      88, 19, 89, 19, 90, 19, 91, 19, 92, 19, 93, 19, 94, 19, 95, 19, 96, 19, 97, 19,
      98, 19, 99, 19, 100, 19, 101, 19, 102, 19, 103, 19, 104, 19, 105, 19, 106, 19, 107, 19,
      108, 19, 109, 19, 110, 19, 111, 19, 112, 19, 113, 19, 114, 19, 115, 19, 116, 19, 117, 19,
      118, 19, 119, 19, 120, 19, 18, 18, 53, 16, 56, 11, 57, 8, 67, 7, 61, 3, 59, 2,
      60, 1,
    };

    private static readonly byte[] ScaleRlTable =
    {
      103, 7, 80, 11, 60, 11, 18, 10, 56, 10, 21, 12, 90, 12, 58, 11, 27, 11, 69, 12,
      84, 15, 48, 15, 86, 14, 47, 13, 19, 10, 32, 9, 78, 6, 5, 5, 28, 4, 53, 5,
      9, 7, 31, 8, 38, 8, 10, 7, 88, 11, 25, 12, 105, 12, 118, 11, 23, 12, 82, 14,
      98, 16, 110, 16, 108, 15, 93, 13, 68, 10, 72, 12, 97, 12, 81, 12, 42, 12, 64, 8,
      4, 4, 1, 2, 7, 6, 14, 7, 0, 9, 55, 9, 61, 9, 117, 10, 24, 12, 44, 12,
      67, 12, 70, 16, 99, 18, 96, 21, 95, 21, 2, 21, 77, 21, 52, 21, 111, 21, 102, 20,
      101, 17, 46, 15, 73, 15, 109, 15, 51, 14, 92, 14, 30, 7, 11, 7, 66, 7, 15, 8,
      16, 8, 116, 9, 65, 9, 57, 10, 59, 10, 115, 9, 12, 7, 35, 9, 17, 9, 41, 9,
      20, 11, 91, 11, 26, 12, 75, 15, 45, 15, 107, 14, 83, 14, 100, 15, 89, 15, 43, 11,
      62, 9, 37, 9, 104, 8, 6, 5, 39, 8, 40, 9, 34, 9, 79, 7, 8, 6, 63, 6,
      87, 12, 94, 14, 49, 14, 50, 13, 22, 11, 119, 10, 33, 9, 36, 9, 113, 11, 106, 12,
      112, 13, 71, 15, 85, 15, 74, 14, 76, 10, 114, 7, 29, 5, 54, 6, 13, 6, 3, 2,
    };

    private static readonly byte[] ScaleRlRun =
    {
      0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
      16, 17, 18, 19, 20, 21, 22, 23, 24, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9,
      10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 0, 1, 2, 3,
      4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22,
      23, 24, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
      17, 18, 19, 20, 21, 22, 23, 24, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10,
      0, 1, 0, 1, 0, 1,
    };

    private static readonly byte[] ScaleRlLevel =
    {
      0, 0, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
      2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
      3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4,
      4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
      4, 4, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5,
      5, 5, 5, 5, 5, 5, 5, 5, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
      7, 7, 8, 8, 9, 9,
    };

    private static readonly byte[] Coef0Lens =
    {
      2, 9, 14, 14, 13, 12, 13, 14, 15, 15, 12, 10, 10, 10, 13, 14, 15, 15, 12,
      11, 13, 14, 14, 13, 15, 15, 14, 12, 12, 8, 10, 10, 15, 15, 14, 13, 14, 14,
      13, 15, 20, 20, 19, 21, 21, 20, 19, 17, 17, 18, 18, 15, 15, 13, 12, 14, 15,
      15, 14, 15, 15, 12, 11, 6, 7, 8, 9, 13, 13, 13, 14, 14, 11, 10, 7, 8,
      14, 14, 14, 14, 12, 13, 13, 12, 12, 12, 11, 9, 13, 14, 14, 12, 11, 11, 11,
      9, 8, 7, 14, 15, 15, 14, 14, 12, 13, 15, 16, 17, 17, 14, 12, 12, 12, 15,
      15, 14, 14, 14, 13, 13, 9, 9, 11, 11, 10, 7, 6, 13, 15, 15, 14, 14, 14,
      13, 14, 15, 15, 13, 14, 14, 14, 14, 10, 9, 10, 10, 11, 11, 10, 8, 9, 13,
      14, 14, 12, 11, 14, 15, 15, 13, 12, 14, 14, 14, 14, 13, 14, 14, 3, 5, 8,
      10, 10, 15, 15, 14, 14, 16, 16, 15, 12, 11, 11, 11, 7, 8, 8, 9, 12, 13,
      13, 12, 14, 15, 15, 13, 10, 11, 11, 13, 14, 14, 13, 14, 14, 11, 10, 13, 15,
      15, 14, 12, 11, 4, 6, 6, 8, 12, 12, 12, 13, 13, 12, 13, 13, 14, 14, 13,
      13, 13, 9, 7, 9, 11, 14, 14, 13, 14, 14, 13, 10, 8, 7, 5, 9, 12, 13,
      14, 15, 15, 12, 12, 10, 14, 14, 13, 12, 13, 14, 14, 12, 13, 13, 12, 12, 12,
      9, 7, 6, 3, 4, 4,
    };

    private static readonly ushort[] Coef0Syms =
    {
      2, 25, 111, 94, 69, 58, 87, 93, 136, 135, 59, 37, 34, 36, 82,
      182, 120, 138, 195, 45, 168, 216, 178, 86, 140, 219, 186, 162, 239, 18,
      156, 35, 127, 236, 109, 85, 180, 253, 88, 147, 268, 264, 256, 266, 270,
      262, 260, 248, 246, 252, 258, 137, 189, 230, 64, 179, 146, 208, 101, 118,
      238, 163, 46, 9, 153, 0, 26, 247, 169, 76, 202, 131, 194, 38, 13,
      19, 132, 106, 191, 97, 65, 198, 77, 62, 66, 164, 48, 27, 81, 183,
      102, 60, 47, 49, 159, 227, 20, 14, 112, 263, 144, 217, 104, 63, 79,
      209, 269, 250, 254, 203, 241, 196, 61, 220, 148, 124, 185, 100, 80, 78,
      193, 28, 50, 235, 41, 1, 10, 171, 226, 150, 103, 114, 115, 170, 105,
      211, 149, 249, 108, 188, 107, 255, 231, 155, 42, 40, 55, 160, 39, 21,
      29, 215, 234, 184, 228, 51, 116, 142, 145, 172, 165, 181, 130, 113, 117,
      89, 128, 204, 3, 7, 154, 157, 43, 141, 265, 133, 225, 271, 244, 221,
      74, 54, 56, 52, 15, 222, 22, 30, 83, 199, 173, 73, 123, 210, 143,
      175, 44, 53, 237, 174, 139, 134, 110, 218, 129, 161, 213, 177, 267, 151,
      125, 67, 223, 5, 11, 192, 23, 214, 243, 166, 200, 176, 68, 224, 187,
      257, 261, 232, 96, 251, 31, 16, 32, 57, 207, 121, 91, 126, 119, 99,
      158, 24, 212, 8, 33, 70, 92, 205, 240, 242, 75, 197, 233, 259, 190,
      98, 71, 201, 122, 206, 72, 90, 95, 84, 167, 245, 229, 17, 12, 4,
      152, 6,
    };

    private static readonly byte[] Coef1Table =
    {
      2, 2, 3, 3, 102, 3, 4, 4, 148, 6, 134, 9, 171, 10, 18, 10, 11, 8, 159, 8,
      14, 9, 156, 14, 235, 15, 61, 15, 38, 13, 153, 13, 48, 14, 49, 14, 23, 11, 203, 13,
      208, 19, 204, 19, 129, 18, 94, 17, 87, 16, 62, 15, 174, 15, 147, 15, 29, 12, 191, 12,
      64, 15, 65, 15, 146, 14, 164, 13, 142, 5, 132, 4, 103, 5, 154, 7, 165, 9, 181, 11,
      109, 12, 30, 12, 86, 16, 92, 16, 239, 15, 138, 14, 39, 13, 50, 14, 115, 15, 238, 21,
      228, 21, 236, 21, 222, 21, 216, 20, 226, 20, 196, 18, 192, 17, 120, 16, 221, 14, 51, 14,
      24, 11, 143, 8, 7, 6, 9, 7, 152, 10, 136, 12, 160, 12, 241, 15, 66, 15, 168, 14,
      219, 14, 113, 14, 193, 12, 19, 10, 173, 10, 105, 8, 149, 9, 15, 9, 205, 13, 207, 13,
      125, 17, 190, 17, 182, 16, 68, 15, 70, 15, 67, 15, 137, 13, 31, 12, 223, 14, 116, 15,
      210, 19, 220, 19, 198, 18, 126, 17, 88, 16, 41, 13, 25, 11, 40, 13, 73, 15, 243, 15,
      53, 14, 195, 12, 183, 11, 225, 14, 52, 14, 71, 15, 121, 16, 89, 16, 170, 14, 55, 14,
      69, 15, 83, 15, 209, 13, 108, 11, 32, 12, 54, 14, 122, 16, 184, 16, 176, 15, 42, 13,
      12, 8, 161, 8, 6, 5, 167, 9, 106, 9, 20, 10, 145, 12, 111, 13, 43, 13, 26, 11,
      175, 10, 107, 10, 34, 12, 33, 12, 197, 12, 74, 15, 128, 17, 232, 20, 212, 20, 224, 19,
      202, 18, 90, 16, 57, 14, 227, 14, 97, 16, 93, 16, 140, 15, 185, 11, 27, 11, 16, 9,
      158, 11, 211, 13, 56, 14, 117, 15, 72, 15, 166, 13, 91, 16, 95, 16, 80, 15, 101, 16,
      194, 17, 127, 17, 82, 15, 21, 10, 144, 10, 177, 10, 151, 6, 10, 7, 157, 7, 8, 6,
      5, 4, 13, 8, 0, 9, 213, 13, 46, 13, 199, 12, 35, 12, 162, 12, 135, 10, 169, 9,
      45, 13, 59, 14, 114, 14, 44, 13, 188, 16, 186, 16, 75, 15, 79, 15, 118, 15, 187, 11,
      112, 13, 139, 14, 178, 15, 81, 15, 110, 12, 28, 11, 163, 8, 133, 6, 104, 6, 17, 9,
      22, 10, 229, 14, 172, 14, 217, 13, 201, 12, 36, 12, 218, 20, 242, 22, 240, 22, 234, 21,
      230, 19, 206, 18, 200, 18, 214, 18, 130, 17, 131, 17, 141, 15, 84, 15, 76, 15, 215, 13,
      58, 14, 231, 14, 233, 14, 180, 15, 77, 15, 37, 12, 189, 11, 179, 10, 155, 10, 47, 13,
      96, 16, 99, 16, 119, 15, 63, 14, 237, 14, 78, 15, 85, 15, 60, 14, 98, 16, 100, 16,
      124, 16, 123, 16, 150, 11, 1, 7,
    };

    private static readonly ushort[] Coef0Run =
    {
      0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25,
      26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53,
      54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77, 78, 79, 80, 81,
      82, 83, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95, 96, 97, 98, 99, 100, 101, 102, 103, 104, 105, 106, 107, 108, 109,
      110, 111, 112, 113, 114, 115, 116, 117, 118, 119, 120, 121, 122, 123, 124, 125, 126, 127, 128, 129, 130, 131, 132, 133, 134, 135, 136, 137,
      138, 139, 140, 141, 142, 143, 144, 145, 146, 147, 148, 149, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
      16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 0, 1, 2, 3,
      4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 0, 1,
      2, 3, 4, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0,
      1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0,
    };

    private static readonly byte[] Coef0Level =
    {
      0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
      2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 3, 3, 3,
      3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 5, 5,
      5, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13, 14, 14, 15, 15, 16, 16, 17, 17, 18,
      18, 19, 19, 20, 20, 21, 21, 22, 22, 23, 23, 24, 24, 25, 25, 26, 26, 27, 27, 28,
    };

    private static readonly ushort[] Coef1Run =
    {
      0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25,
      26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53,
      54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77, 78, 79, 80, 81,
      82, 83, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95, 96, 97, 98, 99, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9,
      10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 0, 1, 2, 3, 4, 5, 6, 7,
      8, 9, 0, 1, 2, 3, 4, 5, 0, 1, 2, 0, 1, 2, 0, 1, 2, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0,
      1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0,
      1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0,
      1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 0, 0,
    };

    private static readonly byte[] Coef1Level =
    {
      0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
      2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3,
      3, 3, 4, 4, 4, 4, 4, 4, 5, 5, 5, 6, 6, 6, 7, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13,
      13, 14, 14, 15, 15, 16, 16, 17, 17, 18, 18, 19, 19, 20, 20, 21, 21, 22, 22, 23, 23, 24, 24, 25, 25, 26, 26, 27,
      27, 28, 28, 29, 29, 30, 30, 31, 31, 32, 32, 33, 33, 34, 34, 35, 35, 36, 36, 37, 37, 38, 38, 39, 39, 40, 40, 41,
      41, 42, 42, 43, 43, 44, 44, 45, 45, 46, 46, 47, 47, 48, 48, 49, 49, 50, 51, 52,
    };

    private static readonly byte[] Vec4Lens =
    {
      1, 6, 8, 10, 10, 10, 10, 8, 8, 10, 10, 9, 8, 8, 9, 12, 12, 11,
      12, 12, 11, 9, 9, 8, 8, 9, 9, 8, 8, 9, 9, 12, 12, 12, 14, 14,
      13, 11, 11, 9, 8, 9, 9, 11, 11, 10, 9, 8, 6, 6, 6, 6, 6, 6,
      11, 11, 10, 11, 11, 10, 10, 11, 11, 9, 7, 6, 7, 7, 6, 6, 6, 5,
      7, 11, 11, 10, 9, 8, 6, 9, 9, 10, 10, 9, 8, 8, 6, 6, 6, 8,
      8, 9, 12, 12, 11, 10, 8, 8, 8, 10, 10, 10, 10, 9, 9, 8, 10, 11,
      11, 9, 8, 8, 8, 9, 9, 10, 11, 12, 12, 9, 9, 9, 8, 8, 7, 7,
      7,
    };

    private static readonly ushort[] Vec4Syms =
    {
      0, 4370, 275, 8195, 4146, 12545, 8225, 290, 4625, 515,
      20, 8706, 8210, 4355, 4131, 16385, 5121, 8961, 321, 1041,
      51, 4641, 546, 4610, 530, 513, 8451, 4385, 4130, 33,
      8211, 5, 66, 4161, 1281, 81, 6, 801, 8196, 8481,
      8449, 4611, 531, 561, 769, 12290, 8226, 19, 4097, 2,
      4369, 274, 4354, 4114, 12291, 16641, 12305, 49, 12321, 260,
      4100, 516, 21, 12546, 8466, 4353, 4371, 4626, 257, 18,
      17, 1, 4386, 8241, 771, 4865, 8705, 8194, 4098, 12561,
      276, 50, 785, 4116, 8209, 4099, 273, 4113, 258, 259,
      4609, 35, 1026, 1025, 16401, 305, 34, 529, 289, 770,
      12289, 4, 4145, 4356, 12306, 8193, 12801, 261, 16386, 4881,
      3, 514, 4129, 545, 306, 36, 4101, 65, 20481, 786,
      4401, 4866, 8721, 291, 8450, 8465, 4115,
    };

    private static readonly byte[] Vec2Table =
    {
      19, 5, 165, 10, 211, 11, 46, 11, 75, 10, 177, 11, 12, 11, 86, 8, 83, 7, 38, 7,
      133, 9, 178, 10, 28, 10, 104, 9, 73, 9, 35, 5, 52, 6, 113, 9, 8, 9, 101, 8,
      69, 7, 0, 3, 71, 8, 119, 9, 91, 10, 179, 10, 114, 8, 166, 10, 10, 10, 44, 10,
      145, 10, 66, 6, 21, 6, 24, 8, 146, 9, 26, 9, 65, 7, 5, 7, 226, 11, 225, 12,
      15, 12, 180, 10, 147, 9, 115, 8, 40, 8, 89, 9, 134, 9, 84, 7, 54, 7, 42, 9,
      60, 10, 31, 11, 193, 11, 181, 10, 76, 10, 148, 9, 37, 6, 67, 6, 33, 6, 3, 6,
      17, 6, 2, 6, 102, 8, 87, 8, 116, 8, 56, 8, 50, 5, 20, 5, 120, 9, 58, 9,
      29, 10, 194, 10, 135, 9, 97, 8, 7, 8, 105, 9, 13, 11, 241, 12, 16, 12, 45, 10,
      149, 9, 74, 9, 98, 7, 23, 7, 85, 7, 70, 7, 195, 10, 161, 10, 129, 9, 72, 8,
      51, 5, 36, 5, 117, 8, 61, 10, 11, 10, 162, 9, 1, 7, 4, 6, 49, 6, 68, 6,
      9, 9, 27, 9, 130, 8, 39, 7, 53, 6, 99, 7, 25, 8, 150, 9, 90, 9, 103, 8,
      163, 9, 196, 10, 210, 10, 136, 9, 121, 9, 41, 8, 131, 8, 43, 9, 164, 9, 118, 8,
      88, 8, 81, 7, 6, 7, 55, 7, 59, 9, 30, 10, 209, 11, 14, 11, 151, 9, 106, 9,
      82, 6, 22, 6, 100, 7, 132, 8, 57, 8, 18, 4, 34, 4,
    };

    private static readonly byte[] Vec1Table =
    {
      7, 5, 32, 8, 59, 10, 60, 10, 83, 11, 82, 11, 62, 10, 33, 8, 45, 9, 61, 10,
      84, 11, 85, 11, 1, 6, 13, 5, 19, 6, 25, 7, 34, 8, 46, 9, 47, 9, 14, 5,
      6, 5, 64, 10, 87, 11, 86, 11, 63, 10, 88, 11, 90, 11, 35, 8, 26, 7, 0, 7,
      48, 9, 65, 10, 66, 10, 36, 8, 15, 5, 20, 6, 91, 11, 89, 11, 67, 10, 49, 9,
      50, 9, 69, 10, 92, 11, 93, 11, 27, 7, 5, 5, 37, 8, 68, 10, 71, 10, 51, 9,
      52, 9, 70, 10, 94, 11, 96, 11, 38, 8, 21, 6, 16, 5, 4, 5, 28, 7, 53, 9,
      95, 11, 97, 11, 73, 10, 39, 8, 29, 7, 72, 10, 98, 11, 99, 11, 54, 9, 40, 8,
      22, 6, 30, 7, 55, 9, 74, 10, 76, 10, 56, 9, 75, 10, 77, 10, 17, 5, 3, 5,
      23, 6, 41, 8, 57, 9, 78, 10, 79, 10, 31, 7, 10, 4, 9, 4, 100, 5, 2, 5,
      11, 4, 8, 4, 18, 5, 42, 8, 58, 9, 80, 10, 81, 10, 43, 8, 44, 8, 24, 6,
      12, 4,
    };
    private const int Vec1Size = 101;

    private static readonly PrefixCode SfVlc = PrefixCode.FromPairs(ScaleTable, -60);
    private static readonly PrefixCode SfRlVlc = PrefixCode.FromPairs(ScaleRlTable, 0);
    private static readonly PrefixCode Coef0Vlc = PrefixCode.FromLengths(Coef0Lens, Coef0Syms, 0);
    private static readonly PrefixCode Coef1Vlc = PrefixCode.FromPairs(Coef1Table, 0);
    private static readonly PrefixCode Vec4Vlc = PrefixCode.FromLengths(Vec4Lens, Vec4Syms, -1);
    private static readonly PrefixCode Vec2Vlc = PrefixCode.FromPairs(Vec2Table, -1);
    private static readonly PrefixCode Vec1Vlc = PrefixCode.FromPairs(Vec1Table, 0);

    private static readonly float[] Sin64 = BuildSin64();
    private static float[] BuildSin64()
    {
      var s = new float[33];
      for (int i = 0; i < 33; i++) s[i] = (float)Math.Sin(i * Math.PI / 64.0);
      return s;
    }

    /// <summary>ff_sine_windows[b]: sin((i + 0.5) * pi / (2n)) for n = 2^b samples.</summary>
    private static readonly float[][] SineWindows = BuildSineWindows();
    private static float[][] BuildSineWindows()
    {
      var w = new float[BlockMaxBits + 1][];
      for (int b = BlockMinBits; b <= BlockMaxBits; b++)
      {
        int n = 1 << b;
        w[b] = new float[n];
        for (int i = 0; i < n; i++) w[b][i] = (float)Math.Sin((i + 0.5) * (Math.PI / (2.0 * n)));
      }
      return w;
    }

    // ── per-stream setup ──────────────────────────────────────────────

    private readonly int _channels;
    private readonly int[] _numSfb = new int[BlockSizes];
    private readonly short[][] _sfbOffsets = new short[BlockSizes][];
    private readonly sbyte[,,] _sfOffsets = new sbyte[BlockSizes, BlockSizes, MaxBands];

    private sealed class Channel
    {
      public int PrevBlockLen, NumSubframes, CurSubframe, DecodedSamples, QuantStep, ReuseSf, ScaleFactorStep, MaxScaleFactor;
      public int ScaleFactorIdx, TableIdx, NumVecCoeffs, CoeffsAt;
      public bool TransmitCoefs, Grouped;
      public readonly int[] SubframeLen = new int[MaxSubframes], SubframeOffset = new int[MaxSubframes];
      public readonly int[][] SavedScaleFactors = { new int[MaxBands], new int[MaxBands] };
      public int[] ScaleFactors;
      public readonly float[] Out = new float[(1 << BlockMaxBits) + (1 << BlockMaxBits) / 2];
    }

    private sealed class ChannelGroup
    {
      public int NumChannels;
      public bool Transform;
      public readonly bool[] TransformBand = new bool[MaxBands];
      public readonly float[] DecorrelationMatrix = new float[MaxChannels * MaxChannels];
      public readonly int[] ChannelData = new int[MaxChannels]; // channel indexes
    }

    private readonly Channel[] _ch;
    private readonly ChannelGroup[] _chgroup = { new(), new() };
    private readonly float[] _tmp = new float[1 << BlockMaxBits];

    // packet / frame state
    private readonly byte[] _frame = new byte[MaxFrameBytes + 8];
    private int _savedBits;
    private bool _packetLoss = true, _skipFrame = true;
    // subframe state
    private int _subframeLen, _channelsForCurSubframe, _numBands, _tableIdx, _escLen, _numChgroups;
    private bool _transmitNumVecCoeffs, _parsedAllSubframes;
    private readonly int[] _channelIndexesForCurSubframe = new int[MaxChannels];

    /// <summary>A decoder for one XMA2 stream of <paramref name="channels"/> (1 or 2) channels at <paramref name="sampleRate"/>.</summary>
    public XmaDecoder(int channels, int sampleRate)
    {
      if (channels < 1 || channels > MaxChannels) throw new NotSupportedException($"XMA streams have 1 or 2 channels, not {channels}.");
      _channels = channels;
      _ch = new Channel[channels];
      for (int i = 0; i < channels; i++) _ch[i] = new Channel { PrevBlockLen = SamplesPerFrame };
      int rate = sampleRate > 44100 ? 48000 : sampleRate > 32000 ? 44100 : sampleRate > 24000 ? 32000 : 24000; // get_rate (XMA)

      // scale factor bands and their offsets for every block size
      for (int i = 0; i < NumPossibleBlockSizes; i++)
      {
        int subframeLen = SamplesPerFrame >> i, band = 1;
        var offsets = _sfbOffsets[i] = new short[MaxBands];
        offsets[0] = 0;
        for (int x = 0; x < MaxBands - 1 && offsets[band - 1] < subframeLen; x++)
        {
          int offset = (subframeLen * 2 * CriticalFreq[x]) / rate + 2;
          offset &= ~3;
          if (offset > offsets[band - 1]) offsets[band++] = (short)offset;
          if (offset >= subframeLen) break;
        }
        offsets[band - 1] = (short)subframeLen;
        _numSfb[i] = band - 1;
      }
      // the scale factor resample matrix
      for (int i = 0; i < NumPossibleBlockSizes; i++)
        for (int b = 0; b < _numSfb[i]; b++)
        {
          int offset = ((_sfbOffsets[i][b] + _sfbOffsets[i][b + 1] - 1) << i) >> 1;
          for (int x = 0; x < NumPossibleBlockSizes; x++)
          {
            int v = 0;
            while (v + 1 < MaxBands && _sfbOffsets[x][v + 1] << x < offset) v++;
            _sfOffsets[i, x, b] = (sbyte)v;
          }
        }
    }

    // ── packets ───────────────────────────────────────────────────────

    /// <summary>
    /// Decodes the packets of a stream (a multiple of 2048 bytes) and appends interleaved samples to
    /// <paramref name="output"/>. The first frame is left out (the decoder's delay) and a whole frame comes out at
    /// the end, so a stream gives frames x 512 samples: exactly the sample count GTA VI's AWC streams state.
    /// (FFmpeg drops 64 samples more at the start; without them the XMA2 and the PS5 build's MP3 of the same sound
    /// line up with MP3's standard delay of 1105 samples.) <paramref name="maxSamples"/> &gt; 0 stops after that
    /// many samples per channel.
    /// </summary>
    public void DecodeAll(ReadOnlySpan<byte> data, List<float> output, long maxSamples = 0)
    {
      long skip = 0, produced = 0;
      var frame = new float[SamplesPerFrame * MaxChannels];
      for (int at = 0; at + PacketSize <= data.Length; at += PacketSize)
      {
        foreach (int n in DecodePacket(data.Slice(at, PacketSize), frame))
        {
          for (int i = 0; i < n; i++)
          {
            if (skip > 0) { skip--; continue; }
            for (int c = 0; c < _channels; c++) output.Add(frame[c * SamplesPerFrame + i]);
            if (maxSamples > 0 && ++produced >= maxSamples) return;
          }
        }
      }
      // end of stream: a last frame of the second half of the last IMDCT, then silence (decode_packet with no data)
      for (int i = 0; i < SamplesPerFrame; i++)
      {
        if (skip > 0) { skip--; continue; }
        for (int c = 0; c < _channels; c++) output.Add(i < SamplesPerFrame / 2 ? _ch[c].Out[i] : 0f);
        if (maxSamples > 0 && ++produced >= maxSamples) return;
      }
    }

    // One packet: its 32-bit header (frames, bits of the frame begun in the packet before, skip, packets to
    // skip), the end of that frame, then whole frames, each prefixed with its length; the last frame may run into
    // the next packet. Yields the samples per channel of each frame decoded (in frame, channel after channel).
    private IEnumerable<int> DecodePacket(ReadOnlySpan<byte> packet, float[] frame)
    {
      var results = new List<int>();
      var gb = new Bits(packet);
      int bufBits = PacketSize * 8;
      gb.Read(6); // number of frames
      int numBitsPrevFrame = gb.Read(Log2FrameSize);
      gb.Skip(3);
      gb.Read(8); // packets to skip (other streams of a multi-stream XMA; an AWC stream is one stream)
      bool packetDone = false;

      if (numBitsPrevFrame > 0)
      {
        int remaining = bufBits - gb.Position;
        if (numBitsPrevFrame >= remaining) { numBitsPrevFrame = remaining; packetDone = true; }
        AppendBits(packet, ref gb, numBitsPrevFrame, append: true);
        if (!_packetLoss && DecodeFrameInto(frame, out bool _)) results.Add(SamplesPerFrame);
      }
      if (_packetLoss)
      {
        _savedBits = 0;
        _packetLoss = false;
      }

      while (!packetDone)
      {
        int remaining = bufBits - gb.Position;
        int frameSize;
        if (remaining > Log2FrameSize && (frameSize = (int)gb.Peek(Log2FrameSize)) != 0 && frameSize <= remaining)
        {
          AppendBits(packet, ref gb, frameSize, append: false);
          if (_packetLoss) break;
          bool got = DecodeFrameInto(frame, out bool more);
          if (got) results.Add(SamplesPerFrame);
          if (_packetLoss) break;
          packetDone = !more;
        }
        else packetDone = true;
        if (bufBits - gb.Position < 0) { _packetLoss = true; break; }
      }

      if (packetDone && !_packetLoss && bufBits - gb.Position > 0)
        AppendBits(packet, ref gb, bufBits - gb.Position, append: false); // the start of a frame that ends in the next packet

      // the frames' samples, copied out one at a time (the caller reads each before the next is decoded)
      return Emit(results, frame);
    }

    private IEnumerable<int> Emit(List<int> results, float[] frame)
    {
      // DecodeFrameInto writes into _pending; hand them out in order
      for (int i = 0; i < results.Count; i++)
      {
        Array.Copy(_pending, i * SamplesPerFrame * MaxChannels, frame, 0, SamplesPerFrame * MaxChannels);
        yield return results[i];
      }
      _pendingCount = 0;
    }

    private float[] _pending = new float[SamplesPerFrame * MaxChannels * 8];
    private int _pendingCount;

    /// <summary>save_bits: copies <paramref name="len"/> bits from the packet into the frame buffer (fresh or appended).</summary>
    private void AppendBits(ReadOnlySpan<byte> packet, ref Bits gb, int len, bool append)
    {
      if (!append) _savedBits = 0;
      if (len <= 0 || (_savedBits + len + 7) >> 3 > MaxFrameBytes)
      {
        _packetLoss = true;
        return;
      }
      if (!append) Array.Clear(_frame);
      for (int i = 0; i < len; i++)
      {
        int bit = gb.Read(1);
        if (bit != 0) _frame[_savedBits >> 3] |= (byte)(0x80 >> (_savedBits & 7));
        else _frame[_savedBits >> 3] &= (byte)~(0x80 >> (_savedBits & 7));
        _savedBits++;
      }
    }

    // ── frames ────────────────────────────────────────────────────────

    /// <summary>decode_frame: decodes the frame in the frame buffer. Returns whether samples came out (not the first frame).</summary>
    private bool DecodeFrameInto(float[] frame, out bool moreFrames)
    {
      moreFrames = false;
      var gb = new Bits(new ReadOnlySpan<byte>(_frame, 0, MaxFrameBytes + 8));
      int len = LenPrefix ? gb.Read(Log2FrameSize) : 0;

      if (!DecodeTileHeader(ref gb)) { _packetLoss = true; return false; }

      // postproc transform
      if (_channels > 1 && gb.Read(1) != 0)
        if (gb.Read(1) != 0)
          gb.Skip(4 * _channels * _channels);
      if (DynamicRangeCompression) gb.Read(8); // drc gain
      if (gb.Read(1) != 0)
      {
        if (gb.Read(1) != 0) gb.Read(Log2(SamplesPerFrame * 2)); // trim start
        if (gb.Read(1) != 0) gb.Read(Log2(SamplesPerFrame * 2)); // trim end
      }

      _parsedAllSubframes = false;
      foreach (var c in _ch) { c.DecodedSamples = 0; c.CurSubframe = 0; c.ReuseSf = 0; }
      while (!_parsedAllSubframes)
        if (!DecodeSubframe(ref gb)) { _packetLoss = true; return false; }

      bool got = !_skipFrame;
      if (got)
      {
        if ((_pendingCount + 1) * SamplesPerFrame * MaxChannels > _pending.Length) Array.Resize(ref _pending, _pending.Length * 2);
        for (int c = 0; c < _channels; c++)
          Array.Copy(_ch[c].Out, 0, _pending, _pendingCount * SamplesPerFrame * MaxChannels + c * SamplesPerFrame, SamplesPerFrame);
        _pendingCount++;
      }
      // reuse the second half of the IMDCT output for the next frame
      foreach (var c in _ch) Array.Copy(c.Out, SamplesPerFrame, c.Out, 0, SamplesPerFrame / 2);
      _skipFrame = false;

      if (LenPrefix)
      {
        if (len != gb.Position + 2) { _packetLoss = true; return got; }
        gb.Skip(len - gb.Position - 1);
      }
      moreFrames = gb.Read(1) != 0;
      return got;
    }

    private static int Log2(int v) => 31 - BitOperations.LeadingZeroCount((uint)v);

    private int DecodeSubframeLength(ref Bits gb, int offset)
    {
      if (offset == SamplesPerFrame - MinSamplesPerSubframe) return MinSamplesPerSubframe;
      if (gb.Position >= _savedBits) return -1;
      int frameLenShift = 0;
      if (MaxSubframeLenBit)
      {
        if (gb.Read(1) != 0) frameLenShift = 1 + gb.Read(SubframeLenBits - 1);
      }
      else frameLenShift = gb.Read(SubframeLenBits);
      int subframeLen = SamplesPerFrame >> frameLenShift;
      return subframeLen < MinSamplesPerSubframe || subframeLen > SamplesPerFrame ? -1 : subframeLen;
    }

    private bool DecodeTileHeader(ref Bits gb)
    {
      Span<int> numSamples = stackalloc int[MaxChannels];
      Span<bool> containsSubframe = stackalloc bool[MaxChannels];
      int channelsForCurSubframe = _channels, minChannelLen = 0;
      foreach (var c in _ch) c.NumSubframes = 0;
      bool fixedLayout = MaxNumSubframes == 1 || gb.Read(1) != 0;
      do
      {
        for (int c = 0; c < _channels; c++)
        {
          if (numSamples[c] == minChannelLen)
            containsSubframe[c] = fixedLayout || channelsForCurSubframe == 1 || minChannelLen == SamplesPerFrame - MinSamplesPerSubframe || gb.Read(1) != 0;
          else containsSubframe[c] = false;
        }
        int subframeLen = DecodeSubframeLength(ref gb, minChannelLen);
        if (subframeLen <= 0) return false;
        minChannelLen += subframeLen;
        for (int c = 0; c < _channels; c++)
        {
          var chan = _ch[c];
          if (containsSubframe[c])
          {
            if (chan.NumSubframes >= MaxSubframes) return false;
            chan.SubframeLen[chan.NumSubframes++] = subframeLen;
            numSamples[c] += subframeLen;
            if (numSamples[c] > SamplesPerFrame) return false;
          }
          else if (numSamples[c] <= minChannelLen)
          {
            if (numSamples[c] < minChannelLen)
            {
              channelsForCurSubframe = 0;
              minChannelLen = numSamples[c];
            }
            ++channelsForCurSubframe;
          }
        }
      } while (minChannelLen < SamplesPerFrame);
      foreach (var chan in _ch)
      {
        int offset = 0;
        for (int i = 0; i < chan.NumSubframes; i++) { chan.SubframeOffset[i] = offset; offset += chan.SubframeLen[i]; }
      }
      return true;
    }

    private bool DecodeChannelTransform(ref Bits gb)
    {
      _numChgroups = 0;
      if (_channels <= 1) return true;
      int remaining = _channelsForCurSubframe;
      if (gb.Read(1) != 0) return false; // "channel transform bit": not supported by FFmpeg either
      for (_numChgroups = 0; remaining > 0 && _numChgroups < _channelsForCurSubframe; _numChgroups++)
      {
        var g = _chgroup[_numChgroups];
        int dataAt = 0;
        g.NumChannels = 0;
        g.Transform = false;
        if (remaining > 2)
        {
          for (int i = 0; i < _channelsForCurSubframe; i++)
          {
            int idx = _channelIndexesForCurSubframe[i];
            if (!_ch[idx].Grouped && gb.Read(1) != 0)
            {
              ++g.NumChannels;
              _ch[idx].Grouped = true;
              g.ChannelData[dataAt++] = idx;
            }
          }
        }
        else
        {
          g.NumChannels = remaining;
          for (int i = 0; i < _channelsForCurSubframe; i++)
          {
            int idx = _channelIndexesForCurSubframe[i];
            if (!_ch[idx].Grouped) g.ChannelData[dataAt++] = idx;
            _ch[idx].Grouped = true;
          }
        }
        if (g.NumChannels == 2)
        {
          if (gb.Read(1) != 0)
          {
            if (gb.Read(1) != 0) return false; // unknown channel transform type
          }
          else
          {
            g.Transform = true;
            // two channels in the stream: M/S
            g.DecorrelationMatrix[0] = 1.0f;
            g.DecorrelationMatrix[1] = -1.0f;
            g.DecorrelationMatrix[2] = 1.0f;
            g.DecorrelationMatrix[3] = 1.0f;
          }
        }
        else if (g.NumChannels > 2)
        {
          return false; // more than two channels: not in an XMA stream
        }
        if (g.Transform)
        {
          if (gb.Read(1) == 0)
            for (int i = 0; i < _numBands; i++) g.TransformBand[i] = gb.Read(1) != 0;
          else
            for (int i = 0; i < _numBands; i++) g.TransformBand[i] = true;
        }
        remaining -= g.NumChannels;
      }
      return true;
    }

    private bool DecodeCoeffs(ref Bits gb, int c)
    {
      var ci = _ch[c];
      var coeffs = ci.Out;
      int at = ci.CoeffsAt;
      bool table1 = gb.Read(1) != 0;
      var vlc = table1 ? Coef1Vlc : Coef0Vlc;
      bool rlMode = false;
      int curCoeff = 0, numZeros = 0;
      Span<float> vals = stackalloc float[4];

      while ((_transmitNumVecCoeffs || !rlMode) && curCoeff + 3 < ci.NumVecCoeffs)
      {
        int idx = Vec4Vlc.Decode(ref gb);
        if (idx < 0)
        {
          for (int i = 0; i < 4; i += 2)
          {
            idx = Vec2Vlc.Decode(ref gb);
            if (idx < 0)
            {
              uint v0 = (uint)Vec1Vlc.Decode(ref gb);
              if (v0 == Vec1Size - 1) v0 += GetLargeVal(ref gb);
              uint v1 = (uint)Vec1Vlc.Decode(ref gb);
              if (v1 == Vec1Size - 1) v1 += GetLargeVal(ref gb);
              vals[i] = v0;
              vals[i + 1] = v1;
            }
            else
            {
              vals[i] = idx >> 4;
              vals[i + 1] = idx & 0xF;
            }
          }
        }
        else
        {
          vals[0] = idx >> 12;
          vals[1] = (idx >> 8) & 0xF;
          vals[2] = (idx >> 4) & 0xF;
          vals[3] = idx & 0xF;
        }
        for (int i = 0; i < 4; i++)
        {
          if (vals[i] != 0)
          {
            coeffs[at + curCoeff] = gb.Read(1) != 0 ? vals[i] : -vals[i];
            numZeros = 0;
          }
          else
          {
            coeffs[at + curCoeff] = 0;
            // run level mode after subframe_len / 256 zeros in a row
            rlMode |= ++numZeros > _subframeLen >> 8;
          }
          ++curCoeff;
        }
      }

      if (curCoeff < _subframeLen)
      {
        Array.Clear(coeffs, at + curCoeff, _subframeLen - curCoeff);
        if (!RunLevelDecode(ref gb, vlc, table1 ? Coef1Level : Coef0Level, table1 ? Coef1Run : Coef0Run, coeffs, at, curCoeff, _subframeLen, _subframeLen, _escLen))
          return false;
      }
      return true;
    }

    /// <summary>ff_wma_get_large_val: an uncompressed coefficient of 8, 16, 24 or 31 bits.</summary>
    private static uint GetLargeVal(ref Bits gb)
    {
      int nBits = 8;
      if (gb.Read(1) != 0)
      {
        nBits += 8;
        if (gb.Read(1) != 0)
        {
          nBits += 8;
          if (gb.Read(1) != 0) nBits += 7;
        }
      }
      return gb.ReadLong(nBits);
    }

    /// <summary>ff_wma_run_level_decode (version 1, WMA Pro).</summary>
    private static bool RunLevelDecode(ref Bits gb, PrefixCode vlc, byte[] levelTable, ushort[] runTable, float[] ptr, int ptrAt,
                                       int offset, int numCoefs, int blockLen, int frameLenBits)
    {
      int coefMask = blockLen - 1;
      for (; offset < numCoefs; offset++)
      {
        int code = vlc.Decode(ref gb);
        if (code > 1)
        {
          offset += runTable[code];
          bool negative = gb.Read(1) == 0;
          ptr[ptrAt + (offset & coefMask)] = negative ? -levelTable[code] : levelTable[code];
        }
        else if (code == 1) break; // end of block
        else
        {
          uint level = GetLargeVal(ref gb);
          if (gb.Read(1) != 0)
          {
            if (gb.Read(1) != 0)
            {
              if (gb.Read(1) != 0) return false; // broken escape sequence
              offset += gb.Read(frameLenBits) + 4;
            }
            else offset += gb.Read(2) + 1;
          }
          bool negative = gb.Read(1) == 0;
          ptr[ptrAt + (offset & coefMask)] = negative ? -(float)level : level;
        }
      }
      return offset <= numCoefs;
    }

    private bool DecodeScaleFactors(ref Bits gb)
    {
      for (int i = 0; i < _channelsForCurSubframe; i++)
      {
        var ch = _ch[_channelIndexesForCurSubframe[i]];
        ch.ScaleFactors = ch.SavedScaleFactors[ch.ScaleFactorIdx == 0 ? 1 : 0];
        var sf = ch.ScaleFactors;
        if (ch.ReuseSf != 0)
        {
          var saved = ch.SavedScaleFactors[ch.ScaleFactorIdx];
          for (int b = 0; b < _numBands; b++) sf[b] = saved[_sfOffsets[_tableIdx, ch.TableIdx, b]];
        }
        if (ch.CurSubframe == 0 || gb.Read(1) != 0)
        {
          if (ch.ReuseSf == 0)
          {
            // DPCM coded scale factors
            ch.ScaleFactorStep = gb.Read(2) + 1;
            int val = 45 / ch.ScaleFactorStep;
            for (int b = 0; b < _numBands; b++)
            {
              val += SfVlc.Decode(ref gb);
              sf[b] = val;
            }
          }
          else
          {
            // run level coded differences to the resampled factors
            for (int b = 0; b < _numBands; b++)
            {
              int idx = SfRlVlc.Decode(ref gb), skip, val, sign;
              if (idx == 0)
              {
                int code = gb.Read(14);
                val = code >> 6;
                sign = (code & 1) - 1;
                skip = (code & 0x3F) >> 1;
              }
              else if (idx == 1) break;
              else
              {
                skip = ScaleRlRun[idx];
                val = ScaleRlLevel[idx];
                sign = gb.Read(1) - 1;
              }
              b += skip;
              if (b >= _numBands) return false;
              sf[b] += (val ^ sign) - sign;
            }
          }
          ch.ScaleFactorIdx = ch.ScaleFactorIdx == 0 ? 1 : 0;
          ch.TableIdx = _tableIdx;
          ch.ReuseSf = 1;
        }
        ch.MaxScaleFactor = sf[0];
        for (int b = 1; b < _numBands; b++) ch.MaxScaleFactor = Math.Max(ch.MaxScaleFactor, sf[b]);
      }
      return true;
    }

    private void InverseChannelTransform()
    {
      var offsets = _sfbOffsets[_tableIdx];
      Span<float> data = stackalloc float[MaxChannels];
      for (int i = 0; i < _numChgroups; i++)
      {
        var g = _chgroup[i];
        if (!g.Transform) continue;
        int n = g.NumChannels;
        for (int b = 0; b < _numBands; b++)
        {
          int end = Math.Min(offsets[b + 1], _subframeLen);
          if (g.TransformBand[b])
          {
            for (int y = offsets[b]; y < end; y++)
            {
              for (int k = 0; k < n; k++) data[k] = _ch[g.ChannelData[k]].Out[_ch[g.ChannelData[k]].CoeffsAt + y];
              int m = 0;
              for (int k = 0; k < n; k++)
              {
                float sum = 0;
                for (int d = 0; d < n; d++) sum += data[d] * g.DecorrelationMatrix[m++];
                _ch[g.ChannelData[k]].Out[_ch[g.ChannelData[k]].CoeffsAt + y] = sum;
              }
            }
          }
          else if (_channels == 2)
          {
            for (int k = 0; k < 2; k++)
            {
              var c = _ch[g.ChannelData[k]];
              for (int y = offsets[b]; y < end; y++) c.Out[c.CoeffsAt + y] *= 181.0f / 128;
            }
          }
        }
      }
    }

    private void Window()
    {
      for (int i = 0; i < _channelsForCurSubframe; i++)
      {
        var ch = _ch[_channelIndexesForCurSubframe[i]];
        int winlen = ch.PrevBlockLen;
        int start = ch.CoeffsAt - (winlen >> 1);
        if (_subframeLen < winlen)
        {
          start += (winlen - _subframeLen) >> 1;
          winlen = _subframeLen;
        }
        var window = SineWindows[Log2(winlen)];
        winlen >>= 1;
        VectorFmulWindow(ch.Out, start, start, start + winlen, window, winlen);
        ch.PrevBlockLen = _subframeLen;
      }
    }

    /// <summary>float_dsp vector_fmul_window (in place: dst and src0 are the same).</summary>
    private static void VectorFmulWindow(float[] buf, int dst, int src0, int src1, float[] win, int len)
    {
      dst += len;
      src0 += len;
      for (int i = -len, j = len - 1; i < 0; i++, j--)
      {
        float s0 = buf[src0 + i], s1 = buf[src1 + j], wi = win[len + i], wj = win[len + j];
        buf[dst + i] = s0 * wj - s1 * wi;
        buf[dst + j] = s0 * wi + s1 * wj;
      }
    }

    private bool DecodeSubframe(ref Bits gb)
    {
      int offset = SamplesPerFrame, subframeLen = SamplesPerFrame, totalSamples = SamplesPerFrame * _channels;
      bool transmitCoeffs = false;
      foreach (var c in _ch)
      {
        c.Grouped = false;
        if (offset > c.DecodedSamples)
        {
          offset = c.DecodedSamples;
          subframeLen = c.SubframeLen[c.CurSubframe];
        }
      }
      _channelsForCurSubframe = 0;
      for (int i = 0; i < _channels; i++)
      {
        var c = _ch[i];
        totalSamples -= c.DecodedSamples;
        if (offset == c.DecodedSamples && subframeLen == c.SubframeLen[c.CurSubframe])
        {
          totalSamples -= c.SubframeLen[c.CurSubframe];
          c.DecodedSamples += c.SubframeLen[c.CurSubframe];
          _channelIndexesForCurSubframe[_channelsForCurSubframe++] = i;
        }
      }
      if (totalSamples == 0) _parsedAllSubframes = true;

      _tableIdx = Log2(SamplesPerFrame / subframeLen);
      _numBands = _numSfb[_tableIdx];
      offset += SamplesPerFrame >> 1;
      for (int i = 0; i < _channelsForCurSubframe; i++) _ch[_channelIndexesForCurSubframe[i]].CoeffsAt = offset;
      _subframeLen = subframeLen;
      _escLen = Log2(_subframeLen - 1) + 1;

      // extended header
      if (gb.Read(1) != 0)
      {
        int numFillBits = gb.Read(2);
        if (numFillBits == 0)
        {
          int len = gb.Read(4);
          numFillBits = (len > 0 ? gb.ReadLong(len) : 0) is uint v ? (int)v + 1 : 1;
        }
        if (gb.Position + numFillBits > _savedBits) return false;
        gb.Skip(numFillBits);
      }
      if (gb.Read(1) != 0) return false; // reserved bit

      if (!DecodeChannelTransform(ref gb)) return false;

      for (int i = 0; i < _channelsForCurSubframe; i++)
      {
        var c = _ch[_channelIndexesForCurSubframe[i]];
        if (c.TransmitCoefs = gb.Read(1) != 0) transmitCoeffs = true;
      }

      if (transmitCoeffs)
      {
        int quantStep = 90 * BitsPerSample >> 4;
        if (_transmitNumVecCoeffs = gb.Read(1) != 0)
        {
          int numBits = Log2((_subframeLen + 3) / 4) + 1;
          for (int i = 0; i < _channelsForCurSubframe; i++)
          {
            int n = gb.Read(numBits) << 2;
            if (n > _subframeLen) return false;
            _ch[_channelIndexesForCurSubframe[i]].NumVecCoeffs = n;
          }
        }
        else
        {
          for (int i = 0; i < _channelsForCurSubframe; i++) _ch[_channelIndexesForCurSubframe[i]].NumVecCoeffs = _subframeLen;
        }
        int step = gb.ReadSigned(6);
        quantStep += step;
        if (step == -32 || step == 31)
        {
          int sign = (step == 31 ? 1 : 0) - 1, quant = 0;
          while (gb.Position + 5 < _savedBits && (step = gb.Read(5)) == 31) quant += 31;
          quantStep += ((quant + step) ^ sign) - sign;
        }
        if (_channelsForCurSubframe == 1)
          _ch[_channelIndexesForCurSubframe[0]].QuantStep = quantStep;
        else
        {
          int modifierLen = gb.Read(3);
          for (int i = 0; i < _channelsForCurSubframe; i++)
          {
            var c = _ch[_channelIndexesForCurSubframe[i]];
            c.QuantStep = quantStep;
            if (gb.Read(1) != 0) c.QuantStep += modifierLen != 0 ? gb.Read(modifierLen) + 1 : 1;
          }
        }
        if (!DecodeScaleFactors(ref gb)) return false;
      }

      // coefficients
      for (int i = 0; i < _channelsForCurSubframe; i++)
      {
        var c = _ch[_channelIndexesForCurSubframe[i]];
        if (c.TransmitCoefs && gb.Position < _savedBits)
        {
          if (!DecodeCoeffs(ref gb, _channelIndexesForCurSubframe[i])) return false;
        }
        else Array.Clear(c.Out, c.CoeffsAt, subframeLen);
      }

      if (transmitCoeffs)
      {
        InverseChannelTransform();
        var offsets = _sfbOffsets[_tableIdx];
        for (int i = 0; i < _channelsForCurSubframe; i++)
        {
          var c = _ch[_channelIndexesForCurSubframe[i]];
          var sf = c.ScaleFactors;
          for (int b = 0; b < _numBands; b++)
          {
            int end = Math.Min(offsets[b + 1], _subframeLen);
            int exp = c.QuantStep - (c.MaxScaleFactor - sf[b]) * c.ScaleFactorStep;
            float quant = (float)Math.Pow(10, exp / 20.0);
            for (int k = offsets[b]; k < end; k++) _tmp[k] = c.Out[c.CoeffsAt + k] * quant;
          }
          // inverse MDCT (half), scaled to [-1, 1]. libavutil's transform has the opposite sign of the textbook
          // formula used here: checked against the PS5 build's MP3 of the same sound (correlation -0.9999 before).
          Imdct.Half(subframeLen, _tmp, c.Out, c.CoeffsAt, -1.0f / (subframeLen >> 1) / (1 << (BitsPerSample - 1)));
        }
      }

      Window();

      for (int i = 0; i < _channelsForCurSubframe; i++)
      {
        var c = _ch[_channelIndexesForCurSubframe[i]];
        if (c.CurSubframe >= c.NumSubframes) return false;
        ++c.CurSubframe;
      }
      return true;
    }

    // ── inverse MDCT ──────────────────────────────────────────────────

    /// <summary>
    /// The half inverse MDCT of libavutil's tx (AV_TX_FLOAT_MDCT, inverse, without AV_TX_FULL_IMDCT): from N
    /// coefficients the N middle samples of the full 2N-sample inverse transform,
    /// out[n] = scale * sum_k X[k] cos(pi/N (n + N + 1/2)(k + 1/2)). Computed with a cosine table per size.
    /// </summary>
    private static class Imdct
    {
      private static readonly Dictionary<int, float[]> Tables = new();
      private static readonly object Gate = new();

      private static float[] Table(int n)
      {
        lock (Gate)
        {
          if (Tables.TryGetValue(n, out var t)) return t;
          t = new float[n * n];
          for (int i = 0; i < n; i++)
            for (int k = 0; k < n; k++)
              t[i * n + k] = (float)Math.Cos(Math.PI / n * (i + n + 0.5) * (k + 0.5));
          Tables[n] = t;
          return t;
        }
      }

      public static void Half(int n, float[] input, float[] output, int outAt, float scale)
      {
        var t = Table(n);
        var x = new ReadOnlySpan<float>(input, 0, n);
        int width = Vector<float>.Count;
        for (int i = 0; i < n; i++)
        {
          var row = new ReadOnlySpan<float>(t, i * n, n);
          var acc = Vector<float>.Zero;
          int k = 0;
          for (; k + width <= n; k += width) acc += new Vector<float>(row.Slice(k)) * new Vector<float>(x.Slice(k));
          float sum = Vector.Dot(acc, Vector<float>.One);
          for (; k < n; k++) sum += row[k] * x[k];
          output[outAt + i] = sum * scale;
        }
      }
    }

    // ── bits ──────────────────────────────────────────────────────────

    /// <summary>Most significant bit first; past the end it reads zeros.</summary>
    internal ref struct Bits
    {
      private readonly ReadOnlySpan<byte> _data;
      public int Position;
      public Bits(ReadOnlySpan<byte> data) { _data = data; Position = 0; }
      public void Skip(int n) => Position += n;
      public int Read(int n) { if (n == 0) return 0; int v = (int)Peek(n); Position += n; return v; }
      public uint ReadLong(int n) => n <= 24 ? (uint)Read(n) : ((uint)Read(n - 16) << 16) | (uint)Read(16);
      public int ReadSigned(int n) { int v = Read(n); return (v << (32 - n)) >> (32 - n); }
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

    /// <summary>A prefix code built as FFmpeg's ff_vlc_init_from_lengths: codes in list order, each the previous + 1 at its length.</summary>
    internal sealed class PrefixCode
    {
      private const int TableBits = 10;
      private readonly int[] _table = new int[1 << TableBits]; // (symbol + offset bias) << 5 | length; 0 = longer code
      private readonly (uint code, int length, int symbol)[] _long;
      private const int Bias = 1 << 16;

      private PrefixCode(List<(uint code, int length, int symbol)> entries)
      {
        var longer = new List<(uint, int, int)>();
        foreach (var (code, length, symbol) in entries)
        {
          if (length <= TableBits)
          {
            int first = (int)(code >> (32 - TableBits)), count = 1 << (TableBits - length);
            for (int i = 0; i < count; i++) _table[first + i] = ((symbol + Bias) << 5) | length;
          }
          else longer.Add((code, length, symbol));
        }
        _long = longer.ToArray();
      }

      private static PrefixCode Build(int count, Func<int, int> length, Func<int, int> symbol, int offset)
      {
        var entries = new List<(uint, int, int)>();
        ulong code = 0;
        for (int i = 0; i < count; i++)
        {
          int len = length(i);
          entries.Add(((uint)code, len, symbol(i) + offset));
          code += 1UL << (32 - len);
        }
        return new PrefixCode(entries);
      }

      /// <summary>From { symbol, length } byte pairs.</summary>
      public static PrefixCode FromPairs(byte[] pairs, int offset) => Build(pairs.Length / 2, i => pairs[2 * i + 1], i => pairs[2 * i], offset);

      public static PrefixCode FromLengths(byte[] lengths, ushort[] symbols, int offset) => Build(lengths.Length, i => lengths[i], i => symbols[i], offset);

      public int Decode(ref Bits gb)
      {
        int e = _table[gb.Peek(TableBits)];
        if (e != 0)
        {
          gb.Position += e & 31;
          return (e >> 5) - Bias;
        }
        uint bits = gb.Peek(24) << 8;
        foreach (var (code, length, symbol) in _long)
        {
          if (length <= 24 ? (bits >> (32 - length)) == (code >> (32 - length)) : Matches(ref gb, code, length))
          {
            gb.Position += length;
            return symbol;
          }
        }
        gb.Position += 1;
        return 0;
      }

      private static bool Matches(ref Bits gb, uint code, int length)
      {
        uint hi = gb.Peek(16), lo;
        gb.Position += 16;
        lo = gb.Peek(length - 16);
        gb.Position -= 16;
        return ((hi << (length - 16)) | lo) == (code >> (32 - length));
      }
    }
  }
}
