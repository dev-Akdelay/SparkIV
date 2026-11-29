/**********************************************************************\

 RageLib - SparkIV
 GTA VI RPF9 cipher data loader.

 Reads the RPF9 block-cipher lookup tables, the 8 crypto contexts and the header
 IV from the user's OWN game executable at runtime. SparkIV embeds NO table or
 key bytes: only fingerprints (region length, a cheap prefilter sum and a
 SHA-256) used to locate and validate the regions inside the executable the user
 owns. This mirrors KeyUtilGTAIV, which ships a key hash and scans the exe for it.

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
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace RageLib.GtaVI.Pc
{
  /// <summary>
  /// Locates and validates the RPF9 cipher data inside the user's game
  /// executable and builds a ready <see cref="Rpf9Cipher"/>. Nothing secret is
  /// stored in SparkIV; the executable is the sole source of the tables, the 8
  /// contexts and the header IV. The user must own the game.
  /// </summary>
  public sealed class Rpf9Secrets
  {
    // --- Fingerprints of the static regions, per platform build ---
    // Only hashes + lengths live here; no table, key or IV bytes are embedded, and
    // nothing computed with them (no test vectors). A new game build needs new
    // fingerprints: the SHA-256 of each region in that build's executable.
    //
    // Tables block: 16 round-1 byte tables (0x1000) + 16 middle-round T-tables (0x4000).
    // Context array: 8 contexts, each 0x1100 (round keys 0x00..0xE0, S-boxes
    // 0xF0..0x10F0, per-context IV 0x10F0..0x1100). context[6] is the index context.
    // Header IV: the global header-span IV (16 bytes).
    // The PS5 eboot holds the same tables (same bytes) and its own contexts and header IV,
    // in the same layout (tools/re/ps5/find_contexts.py, ps5_secrets.py).
    private sealed record Region(long OffsetHint, int Length, uint Prefilter, string Sha256);

    private sealed record Build(string Platform, string ExecutableName, Region Tables, Region Contexts, Region HeaderIv);

    private static readonly Build[] Builds =
    {
      new Build("Xbox Series", "game_scarlett_master.exe",
        new Region(0x6035D30, 0x5000, 0x00001FE0, "39dff6172873bac1b93b0aa26d2e31146404f3f40c2261492c9c45b313f1e38e"),
        new Region(0x66E6B64, 0x8800, 0x00001BDF, "1fbfd828c039ebce4ab372b3dea13943b6933cbb03cb8cf3a2ca844ac26e4968"),
        new Region(0x62FC270, 0x10, 0x000008AD, "70ad3893679946abe55fa553f19856c1f81401bee02380885084a418c64ff2e3")),
      // eboot.bin is a decrypted SELF; the regions are file offsets in it (the code and data segments are stored plain)
      new Build("PlayStation 5", "eboot.bin",
        new Region(0x9B81130, 0x5000, 0x00001FE0, "39dff6172873bac1b93b0aa26d2e31146404f3f40c2261492c9c45b313f1e38e"),
        new Region(0x9EB6C44, 0x8800, 0x00001DA7, "6736f3daa174ec1ddb5baf776de0750abc7bb253ecf502c41f508fa0cbe2ad0a"),
        new Region(0x9B0DE30, 0x10, 0x00000763, "4462efff574a1c4197a72334eb825a06c418e6874a04eabb786e2b10b9ccd5dc")),
    };

    private const int ContextStride = 0x1100;
    private const int ContextCount = 8;

    private const int PrefilterLen = 64;

    /// <summary>The executable names of the supported builds (Xbox Series, PlayStation 5).</summary>
    public static IReadOnlyList<string> ExecutableNames { get; } = Array.ConvertAll(Builds, b => b.ExecutableName);

    /// <summary>The GTA VI executable the data is read from (the Xbox build's name).</summary>
    public string ExecutableName => Builds[0].ExecutableName;

    /// <summary>The platform of the executable the last <see cref="Load"/> read, e.g. "PlayStation 5".</summary>
    public string Platform { get; private set; }

    /// <summary>
    /// Reads the cipher tables, the 8 contexts and the header IV from the given
    /// game executable and returns a ready cipher. The build is chosen by the file name
    /// (eboot.bin = PlayStation 5), the other builds are tried after it. Throws if a
    /// region cannot be located or fails validation (e.g. an unsupported build).
    /// </summary>
    /// <summary>
    /// Whether <paramref name="executablePath"/> holds the RPF9 cipher data of a supported build. Cheap when the
    /// regions are at their usual places (a few reads, no 200 MB load); otherwise the full search of
    /// <see cref="Load"/> decides. For the folder check, so another game's eboot.bin is turned down at once.
    /// </summary>
    public static bool HasCipherData(string executablePath)
    {
      if (string.IsNullOrEmpty(executablePath) || !File.Exists(executablePath))
        return false;
      try
      {
        using (var fs = File.OpenRead(executablePath))
        {
          foreach (var build in Builds)
          {
            if (AtHint(fs, build.Tables) && AtHint(fs, build.Contexts) && AtHint(fs, build.HeaderIv))
              return true;
          }
        }
        new Rpf9Secrets().Load(executablePath);
        return true;
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
      {
        return false;
      }
    }

    private static bool AtHint(FileStream fs, Region region)
    {
      if (region.OffsetHint < 0 || region.OffsetHint + region.Length > fs.Length)
        return false;
      var data = new byte[region.Length];
      fs.Position = region.OffsetHint;
      fs.ReadExactly(data);
      return string.Equals(Convert.ToHexString(SHA256.HashData(data)), region.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public Rpf9Cipher Load(string executablePath)
    {
      if (string.IsNullOrEmpty(executablePath) || !File.Exists(executablePath))
        throw new FileNotFoundException("GTA VI executable not found.", executablePath);

      byte[] exe = File.ReadAllBytes(executablePath);
      string name = Path.GetFileName(executablePath);
      var order = new List<Build>(Builds);
      order.Sort((a, b) => (string.Equals(b.ExecutableName, name, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                         - (string.Equals(a.ExecutableName, name, StringComparison.OrdinalIgnoreCase) ? 1 : 0));
      InvalidDataException first = null;
      foreach (var build in order)
      {
        try
        {
          byte[] tables = Locate(exe, build.Tables, "tables", out long tablesOffset);
          byte[] contexts = Locate(exe, build.Contexts, "contexts", out _);
          byte[] headerIv = Locate(exe, build.HeaderIv, "header IV", out _);
          Rpf9Cipher cipher = BuildCipher(tables, contexts, headerIv);
          Validate(cipher);
          LoadPayload(exe, cipher, tablesOffset); // member-payload cipher data (optional; same exe)
          Platform = build.Platform;
          return cipher;
        }
        catch (InvalidDataException ex)
        {
          first ??= ex;
        }
      }
      throw first;
    }

    // --- Member-payload cipher data ---
    // The encrypted members use the same table cipher as the TOC with a separate
    // table set (payload Input/Mixed) and per-key material reached through a small
    // descriptor array. All of it is static data in the user's executable. The payload
    // tables lie 0xA000 / 0xB000 after the TOC tables in both builds (the table sets are
    // identical). The descriptor array (records: u32 0x02000000, u32 key id, u64 pointer
    // to the key blob, u64 0x10F4) is found by its shape; its pointers are virtual
    // addresses in the Xbox exe, and 0 in the PS5 eboot, where relocations set them at
    // load time (Ps5Eboot). On any mismatch the payload path stays off and members keep
    // their "encrypted" label (nothing is embedded in SparkIV).
    private const int PayloadInputAfterTables = 0xA000;   // 16 x 256 byte tables
    private const int PayloadMixedAfterTables = 0xB000;   // 16 x 256 u32 T-tables
    private const int KeyBlobSize = 0x10f4;
    private const uint PayloadKeyKind = 0x2718ce5d;

    private static void LoadPayload(byte[] exe, Rpf9Cipher cipher, long tablesOffset)
    {
      try
      {
        // pointer -> file offset: PE (Xbox) by section table, SELF (PS5) by segments + relocations
        Func<long, long> pointerTarget;
        Ps5Eboot self = Ps5Eboot.Open(exe);
        if (self != null)
        {
          pointerTarget = null; // set below, once the pointers are known
        }
        else
        {
          int pe = BitConverter.ToInt32(exe, 0x3C);
          if (pe <= 0 || pe + 4 > exe.Length || BitConverter.ToUInt32(exe, pe) != 0x00004550) return; // "PE\0\0"
          int numSec = BitConverter.ToUInt16(exe, pe + 6);
          int optSize = BitConverter.ToUInt16(exe, pe + 20);
          ulong imageBase = BitConverter.ToUInt64(exe, pe + 24 + 24); // PE32+ ImageBase
          int sh = pe + 24 + optSize;
          var secs = new (long va, long end, long raw)[numSec];
          for (int i = 0; i < numSec; i++)
          {
            int o = sh + i * 40;
            long va = BitConverter.ToUInt32(exe, o + 12);
            long vsize = BitConverter.ToUInt32(exe, o + 8);
            long rsize = BitConverter.ToUInt32(exe, o + 16);
            secs[i] = (va, va + Math.Max(vsize, rsize), BitConverter.ToUInt32(exe, o + 20));
          }
          pointerTarget = at =>
          {
            long rva = (long)(BitConverter.ToUInt64(exe, (int)at) - imageBase);
            foreach (var s in secs)
              if (rva >= s.va && rva < s.end) return rva - s.va + s.raw;
            return -1;
          };
        }

        byte[] Read(long raw, int size)
        {
          if (raw < 0 || raw + size > exe.Length) return null;
          var b = new byte[size];
          Array.Copy(exe, raw, b, 0, size);
          return b;
        }

        byte[] input = Read(tablesOffset + PayloadInputAfterTables, 0x1000);
        byte[] mixedBytes = Read(tablesOffset + PayloadMixedAfterTables, 0x1000 * 4);
        if (input == null || mixedBytes == null) return;

        // The round-1 lane 0 must be a byte permutation (cheap sanity check).
        var seen = new bool[256];
        for (int i = 0; i < 256; i++) seen[input[i]] = true;
        for (int v = 0; v < 256; v++) if (!seen[v]) return;

        var mixed = new uint[0x1000];
        for (int i = 0; i < 0x1000; i++) mixed[i] = BitConverter.ToUInt32(mixedBytes, i * 4);

        var records = FindKeyDescriptors(exe);
        if (records.Count == 0) return;
        if (self != null)
        {
          // the pointers are 0 in the file; the relocations name their targets
          var at = new Dictionary<long, ulong>();
          foreach (long o in records)
            if (self.VirtualAddress(o + 8) is ulong va) at[o + 8] = va;
          var targets = self.RelocationTargets(at.Values);
          pointerTarget = p => at.TryGetValue(p, out ulong va) && targets.TryGetValue(va, out ulong t) ? self.FileOffset(t) : -1;
        }

        var keys = new Dictionary<uint, Rpf9Cipher.PayloadKey>();
        foreach (long o in records)
          {
            uint id = BitConverter.ToUInt32(exe, (int)o + 4);
            byte[] blob = Read(pointerTarget(o + 8), KeyBlobSize);
            if (blob == null) continue;
            var words = new uint[60];
            for (int i = 0; i < 60; i++) words[i] = BitConverter.ToUInt32(blob, 4 + i * 4);
            var output = new byte[0x1000];
            Array.Copy(blob, 244, output, 0, 0x1000);
            keys[id] = new Rpf9Cipher.PayloadKey
            {
              Kind = BitConverter.ToUInt32(blob, 0),
              Words = words,
              Output = output,
            };
          }

        bool anyPayload = false;
        foreach (var k in keys.Values) if (k.Kind == PayloadKeyKind) { anyPayload = true; break; }
        if (!anyPayload) return;

        cipher.PayloadInput = input;
        cipher.PayloadMixed = mixed;
        cipher.PayloadKeys = keys;
      }
      catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OverflowException)
      {
        // Unsupported build layout: payload decryption stays unavailable.
      }
    }

    /// <summary>
    /// The file offsets of the key descriptors: the first run of at least 8 records (u32 0x02000000, u32 id,
    /// u64 pointer, u64 0x10F4) at a 24-byte stride, gaps of other records allowed (21 records in both builds).
    /// </summary>
    private static List<long> FindKeyDescriptors(byte[] exe)
    {
      ReadOnlySpan<byte> size = stackalloc byte[] { 0xF4, 0x10, 0, 0, 0, 0, 0, 0 };
      bool IsRecord(long o) => o >= 0 && o + 24 <= exe.Length
        && BitConverter.ToUInt32(exe, (int)o) == 0x02000000 && BitConverter.ToUInt64(exe, (int)o + 16) == KeyBlobSize;
      int from = 0;
      while (from < exe.Length)
      {
        int i = exe.AsSpan(from).IndexOf(size);
        if (i < 0) break;
        long rec = from + i - 16;
        if (IsRecord(rec))
        {
          var run = new List<long>();
          for (long o = rec, misses = 0; o + 24 <= exe.Length && misses < 3; o += 24)
          {
            if (IsRecord(o)) { run.Add(o); misses = 0; }
            else misses++;
          }
          if (run.Count >= 8) return run;
        }
        from += i + 8;
      }
      return new List<long>();
    }

    private static Rpf9Cipher BuildCipher(byte[] tables, byte[] contexts, byte[] headerIv)
    {
      var c = new Rpf9Cipher();

      // Round-1 byte tables: first 0x1000 bytes (16 lanes x 256), used flat.
      c.ByteTables = new byte[0x1000];
      Array.Copy(tables, 0, c.ByteTables, 0, 0x1000);

      // Middle-round T-tables: next 0x4000 bytes = 16 tables of 256 LE u32.
      c.T = new uint[16][];
      for (int k = 0; k < 16; k++)
      {
        var t = new uint[256];
        int baseOff = 0x1000 + k * 0x400;
        for (int i = 0; i < 256; i++)
          t[i] = BitConverter.ToUInt32(tables, baseOff + i * 4);
        c.T[k] = t;
      }

      // The 8 contexts, each 0x1100 bytes.
      c.Contexts = new Rpf9Cipher.Context[ContextCount];
      for (int n = 0; n < ContextCount; n++)
      {
        int off = n * ContextStride;
        var ctx = new Rpf9Cipher.Context();
        for (int i = 0; i < 56; i++)
          ctx.RoundKeys[i] = BitConverter.ToUInt32(contexts, off + i * 4);
        Array.Copy(contexts, off + 0xF0, ctx.SBoxes, 0, 0x1000);
        Array.Copy(contexts, off + 0x10F0, ctx.Iv, 0, 16);
        c.Contexts[n] = ctx;
      }

      c.HeaderIv = new byte[16];
      Array.Copy(headerIv, 0, c.HeaderIv, 0, 16);
      return c;
    }

    private static void Validate(Rpf9Cipher c)
    {
      // Each of the 16 S-boxes of every context must be a permutation of 0..255.
      var seen = new bool[256];
      for (int n = 0; n < c.Contexts.Length; n++)
      {
        byte[] sb = c.Contexts[n].SBoxes;
        for (int k = 0; k < 16; k++)
        {
          Array.Clear(seen);
          for (int i = 0; i < 256; i++)
            seen[sb[k * 256 + i]] = true;
          for (int v = 0; v < 256; v++)
            if (!seen[v])
              throw new InvalidDataException(
                $"RPF9 context {n} S-box {k} is not a permutation — wrong data located in the executable.");
        }
      }
      // No known-answer test: its expected outputs would be data derived from the
      // executable's secrets. The SHA-256 fingerprints in Locate prove the regions,
      // and opening an archive proves the cipher (its TOC must decode).
    }

    /// <summary>
    /// Returns the bytes of one region, located inside <paramref name="exe"/>.
    /// Tries the known build offset first, then scans the whole file (prefilter
    /// sum, verified by SHA-256) so a relocated/updated build still validates.
    /// </summary>
    private static byte[] Locate(byte[] exe, Region region, string what, out long offset) =>
      Locate(exe, region.OffsetHint, region.Length, region.Prefilter, region.Sha256, what, out offset);

    private static byte[] Locate(byte[] exe, long hint, int length, uint prefilter, string sha256Hex, string what, out long offset)
    {
      offset = hint;
      if (hint >= 0 && hint + length <= exe.Length
          && HashHex(exe.AsSpan((int)hint, length)) == sha256Hex)
        return exe.AsSpan((int)hint, length).ToArray();

      if (exe.Length >= length)
      {
        int pfLen = Math.Min(PrefilterLen, length);
        long limit = exe.Length - length;
        uint sum = 0;
        for (int i = 0; i < pfLen; i++)
          sum += exe[i];

        for (long off = 0; off <= limit; off++)
        {
          if (sum == prefilter && HashHex(exe.AsSpan((int)off, length)) == sha256Hex)
          {
            offset = off;
            return exe.AsSpan((int)off, length).ToArray();
          }

          sum -= exe[off];
          long next = off + pfLen;
          if (next < exe.Length)
            sum += exe[next];
        }
      }

      throw new InvalidDataException(
        $"Could not locate the RPF9 {what} region in the game executable — this build may be unsupported.");
    }

    private static string HashHex(ReadOnlySpan<byte> data) =>
      Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
  }
}
