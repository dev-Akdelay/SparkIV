/**********************************************************************\

 RageLib - SparkIV
 GTA VI drawables: models (.zdr), model dictionaries (.zdd) and
 fragments (.zft), Xbox Series and PlayStation 5 (.pdr / .pdd / .pft).

 Layout worked out from the game's files (2026-11-29), see
 docs/GtaVI/formats/drawable.md.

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
using System.IO;
using System.Text;

namespace RageLib.GtaVI.Models
{
  /// <summary>
  /// A texture a shader uses: the hash of the shader parameter (<see cref="Rpf9DrawableReader.DiffuseParameter"/> ...),
  /// the 32-bit hash of the texture's name and the 64-bit key of its texture pool entry (TTPF asset key).
  /// </summary>
  public readonly record struct Rpf9TextureRef(int Slot, uint ParameterHash, uint NameHash, ulong AssetKey);

  /// <summary>A shader of a drawable: the hash of its name and the textures it uses.</summary>
  public sealed class Rpf9Shader
  {
    public uint NameHash { get; init; }
    public IReadOnlyList<Rpf9TextureRef> Textures { get; init; } = Array.Empty<Rpf9TextureRef>();
  }

  /// <summary>One geometry, decoded: positions, normals and texture coordinates (per vertex), triangles.</summary>
  public sealed class Rpf9Mesh
  {
    public int ShaderIndex { get; init; }
    public int VertexCount { get; init; }
    /// <summary>x, y, z per vertex.</summary>
    public float[] Positions { get; init; } = Array.Empty<float>();
    /// <summary>x, y, z per vertex, or null.</summary>
    public float[]? Normals { get; init; }
    /// <summary>u, v per vertex (Direct3D: v down), or null.</summary>
    public float[]? Uvs { get; init; }
    /// <summary>Second texture coordinates, or null.</summary>
    public float[]? Uvs2 { get; init; }
    /// <summary>r, g, b, a (0..1) per vertex, or null.</summary>
    public float[]? Colors { get; init; }
    /// <summary>Three vertex indices per triangle.</summary>
    public int[] Indices { get; init; } = Array.Empty<int>();
    public int Meshlets { get; init; }
    public int TriangleCount => Indices.Length / 3;
  }

  /// <summary>
  /// A bone of the skeleton (0x50 bytes: rotation quaternion x, y, z, w at +0, translation at +0x10, scale at
  /// +0x20, name pointer at +0x30, parent index at +0x46) and where it ends up: its position and axes in the
  /// model (the parents' transforms applied).
  /// </summary>
  public sealed class Rpf9Bone
  {
    public string Name { get; init; } = "";
    public int Parent { get; init; } = -1;
    public float[] Rotation { get; init; } = { 0, 0, 0, 1 };
    public float[] Translation { get; init; } = new float[3];
    /// <summary>Position in the model.</summary>
    public float[] Position { get; set; } = new float[3];
    /// <summary>Rotation in the model, row-major 3×3 (column k = the bone's axis k).</summary>
    public float[] Axes { get; set; } = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
  }

  /// <summary>A drawable: its name, its meshes per level of detail (0 = high .. 3 = very low), its shaders.</summary>
  public sealed class Rpf9Drawable
  {
    public string Name { get; init; } = "";
    /// <summary>The skeleton's bones (drawable +0x18: bones at +0x28, count u16 at +0x6C); empty without one.</summary>
    public IReadOnlyList<Rpf9Bone> Bones { get; init; } = Array.Empty<Rpf9Bone>();
    public List<Rpf9Mesh>[] Lods { get; } = { new(), new(), new(), new() };
    public float[] LodDistances { get; init; } = new float[4];
    public IReadOnlyList<Rpf9Shader> Shaders { get; init; } = Array.Empty<Rpf9Shader>();
    /// <summary>Bounding box of the drawable (min x, y, z, max x, y, z).</summary>
    public float[] Bounds { get; init; } = new float[6];
    /// <summary>Geometries that could not be read, with the reason.</summary>
    public List<string> Problems { get; } = new();
  }

  /// <summary>
  /// Reads GTA VI drawables. Vertex data is quantized and split into one stream per attribute
  /// (structure of arrays), the index buffer holds meshlets (up to 128 triangles, local 7-bit
  /// indices into a per-meshlet vertex list). Both builds share the format.
  /// </summary>
  public static class Rpf9DrawableReader
  {
    private const ulong SystemBase = 0x50000000, GraphicsBase = 0x60000000;

    /// <summary>Resource extension codes (Rpf9Extensions) of drawables.</summary>
    public const byte DrawableCode = 2, FragmentCode = 3, DictionaryCode = 4;

    /// <summary>
    /// Shader parameter hashes of texture slots, named by what their textures hold (the names themselves are not
    /// known): the colour texture (always the first slot, sRGB), the normal map, the specular / material mask.
    /// </summary>
    public const uint DiffuseParameter = 0xC8E8C282, NormalParameter = 0xC6F46E79, SpecularParameter = 0x1E77BF4C;

    /// <summary>
    /// The name hash of the texture vehicles' and peds' shaders put in their diffuse slot (asset key 5D7A3A87CC19967D,
    /// in no pool): a placeholder for the paint or the ped variation's texture chosen at run time.
    /// </summary>
    public const uint PlaceholderTexture = 0x5C74C225;

    public static bool IsDrawableExtension(string extension)
    {
      string e = extension.ToLowerInvariant();
      return e is ".zdr" or ".zdd" or ".zft" or ".pdr" or ".pdd" or ".pft";
    }

    /// <summary>
    /// The drawables of a resource: one for a model or a fragment's main body, every entry of a dictionary.
    /// <paramref name="code"/> is the resource's extension code (2 model, 3 fragment, 4 dictionary).
    /// </summary>
    public static List<Rpf9Drawable> Read(byte code, ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics)
    {
      var r = new Reader(system.ToArray(), graphics.ToArray());
      var roots = new List<int>();
      switch (code)
      {
        case DrawableCode:
          roots.Add(0);
          break;
        case FragmentCode:
          roots.Add(r.Ptr(0x18));
          break;
        case DictionaryCode:
          {
            int count = r.U16(0x28), array = r.Ptr(0x30);
            if (count > 4096) throw new InvalidDataException("Too many drawables in the dictionary.");
            for (int i = 0; i < count; i++) roots.Add(r.Ptr(array + i * 8));
            break;
          }
        default:
          throw new InvalidDataException("Not a drawable resource (extension code " + code + ").");
      }
      var list = new List<Rpf9Drawable>(roots.Count);
      foreach (int root in roots) list.Add(ReadDrawable(r, root));
      return list;
    }

    private static Rpf9Drawable ReadDrawable(Reader r, int d)
    {
      string name = "";
      if (r.TryPtr(d + 0xA8, out int namePtr)) name = r.CString(namePtr);
      var shaders = ReadShaders(r, d);
      var bounds = new float[6];
      for (int i = 0; i < 3; i++) { bounds[i] = r.F32(d + 0x30 + i * 4); bounds[3 + i] = r.F32(d + 0x40 + i * 4); }
      var drawable = new Rpf9Drawable
      {
        Name = name.EndsWith(".#dr", StringComparison.Ordinal) || name.EndsWith(".#ft", StringComparison.Ordinal) ? name[..^4] : name,
        LodDistances = new[] { r.F32(d + 0x70), r.F32(d + 0x74), r.F32(d + 0x78), r.F32(d + 0x7C) },
        Shaders = shaders,
        Bounds = bounds,
        Bones = ReadBones(r, d),
      };
      for (int lod = 0; lod < 4; lod++)
      {
        if (!r.TryPtr(d + 0x50 + lod * 8, out int list)) continue;
        int models = r.U16(list + 8), array = r.Ptr(list);
        for (int m = 0; m < models && m < 256; m++)
        {
          int model = r.Ptr(array + m * 8);
          int geometries = r.U16(model + 0x10), geoArray = r.Ptr(model + 8);
          r.TryPtr(model + 0x20, out int shaderIndices);
          for (int g = 0; g < geometries && g < 1024; g++)
          {
            try
            {
              int shader = shaderIndices != 0 ? r.U16(shaderIndices + g * 2) : 0;
              drawable.Lods[lod].Add(ReadGeometry(r, r.Ptr(geoArray + g * 8), shader));
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException)
            {
              drawable.Problems.Add($"LOD {lod}, model {m}, geometry {g}: {ex.Message}");
            }
          }
        }
      }
      return drawable;
    }

    private static List<Rpf9Bone> ReadBones(Reader r, int d)
    {
      var bones = new List<Rpf9Bone>();
      try
      {
        if (!r.TryPtr(d + 0x18, out int skeleton) || !r.TryPtr(skeleton + 0x28, out int array)) return bones;
        int count = r.U16(skeleton + 0x6C);
        if (count > 4096) return bones;
        for (int i = 0; i < count; i++)
        {
          int b = array + i * 0x50;
          var bone = new Rpf9Bone
          {
            Name = r.TryPtr(b + 0x30, out int name) ? r.CString(name) : "",
            Parent = (short)r.U16(b + 0x46),
            Rotation = new[] { r.F32(b), r.F32(b + 4), r.F32(b + 8), r.F32(b + 12) },
            Translation = new[] { r.F32(b + 0x10), r.F32(b + 0x14), r.F32(b + 0x18) },
          };
          // in the model: parent rotation × own, parent position + parent rotation × own translation
          float[] m = Matrix(bone.Rotation);
          if (bone.Parent >= 0 && bone.Parent < i)
          {
            var p = bones[bone.Parent];
            bone.Axes = Multiply(p.Axes, m);
            var t = bone.Translation;
            bone.Position = new[]
            {
              p.Position[0] + p.Axes[0] * t[0] + p.Axes[1] * t[1] + p.Axes[2] * t[2],
              p.Position[1] + p.Axes[3] * t[0] + p.Axes[4] * t[1] + p.Axes[5] * t[2],
              p.Position[2] + p.Axes[6] * t[0] + p.Axes[7] * t[1] + p.Axes[8] * t[2],
            };
          }
          else
          {
            bone.Axes = m;
            bone.Position = (float[])bone.Translation.Clone();
          }
          bones.Add(bone);
        }
      }
      catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
      {
        bones.Clear();
      }
      return bones;
    }

    private static float[] Matrix(float[] q)
    {
      float x = q[0], y = q[1], z = q[2], w = q[3];
      return new[]
      {
        1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w),
        2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w),
        2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y),
      };
    }

    private static float[] Multiply(float[] a, float[] b)
    {
      var c = new float[9];
      for (int i = 0; i < 3; i++)
        for (int j = 0; j < 3; j++)
          c[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
      return c;
    }

    private static List<Rpf9Shader> ReadShaders(Reader r, int d)
    {
      var list = new List<Rpf9Shader>();
      if (!r.TryPtr(d + 0x10, out int group) || !r.TryPtr(group + 0x10, out int array)) return list;
      int count = r.U16(group + 0x18);
      for (int i = 0; i < count && i < 1024; i++)
      {
        var textures = new List<Rpf9TextureRef>();
        uint nameHash = 0;
        try
        {
          int shader = r.Ptr(array + i * 8);
          nameHash = r.U32(shader);
          if (r.TryPtr(shader + 0x20, out int parameters) && r.TryPtr(shader + 0x10, out int slots))
          {
            int slotCount = (int)((r.U64(parameters) >> 8) & 0xFF);
            for (int s = 0; s < slotCount; s++)
            {
              if (!r.TryPtr(slots + s * 8, out int slot) || !r.TryPtr(slot + 0x30, out int texture)) continue;
              textures.Add(new Rpf9TextureRef(s, r.U32(parameters + 8 + s * 8), r.U32(texture - 8), r.U64(texture + 8)));
            }
          }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException) { /* shader without textures */ }
        list.Add(new Rpf9Shader { NameHash = nameHash, Textures = textures });
      }
      return list;
    }

    // ── geometry ───────────────────────────────────────────────────────

    private static Rpf9Mesh ReadGeometry(Reader r, int geometry, int shader)
    {
      int vertexBuffer = r.Ptr(geometry + 8), indexInfo = r.Ptr(geometry + 0x40);
      int vb = r.GfxPtr(vertexBuffer + 0x18), vbBytes = checked((int)r.U32(vertexBuffer + 8) * 4);
      int indexBuffer = r.Ptr(indexInfo);
      int ib = r.GfxPtr(indexBuffer + 0x18), ibBytes = checked((int)r.U32(indexBuffer + 8) * 4);
      var g = r.Graphics;
      if (vb < 0 || vbBytes < 0x80 || vb + vbBytes > g.Length || ib < 0 || ib + ibBytes > g.Length || ibBytes < 12)
        throw new InvalidDataException("Vertex or index buffer outside the graphics section.");

      var (indices, vertexCount, meshlets) = ReadMeshlets(g.AsSpan(ib, ibBytes));
      var v = g.AsSpan(vb, vbBytes);

      // 24 attribute slots: low byte format, the rest the stream's offset / 2 from the buffer's start
      var slots = new uint[24];
      for (int i = 0; i < 24; i++) slots[i] = BinaryPrimitives.ReadUInt32LittleEndian(v.Slice(i * 4));
      int length = v.Length;
      int StreamOffset(int slot, int stride)
      {
        uint d = slots[slot];
        if (d == 0) return -1;
        int offset = checked((int)(d >> 8) * 2);
        return offset + (long)stride * vertexCount <= length ? offset : -1;
      }

      // (format 0x63: three floats, in the few geometries stored without quantizing: water surfaces)
      var positions = (slots[0] & 0xFF) == 0x63 && StreamOffset(0, 12) is int fo && fo >= 0
        ? ReadFloats(v.Slice(fo), vertexCount * 3)
        : ReadPositions(v, StreamOffset(0, 8), vertexCount, slots[0] & 0xFF);
      float[]? normals = null, uvs = null, uvs2 = null, colors = null;
      int normalFormat = (int)(slots[2] & 0xFF);
      if (normalFormat is 0x21 or 0x27 && StreamOffset(2, 4) is int no && no >= 0)
        normals = ReadNormals(v.Slice(no), vertexCount, normalFormat == 0x21);
      else if (normalFormat == 0x63 && StreamOffset(2, 12) is int nf && nf >= 0)
        normals = ReadFloats(v.Slice(nf), vertexCount * 3);
      uvs = ReadUvs(v, slots[3], StreamOffset(3, Stride(slots[3])), vertexCount);
      uvs2 = ReadUvs(v, slots[4], StreamOffset(4, Stride(slots[4])), vertexCount);
      if ((slots[1] & 0xFF) == 0x26 && StreamOffset(1, 4) is int co && co >= 0)
      {
        colors = new float[vertexCount * 4];
        for (int i = 0; i < colors.Length; i++) colors[i] = v[co + i] / 255f;
      }
      return new Rpf9Mesh
      {
        ShaderIndex = shader, VertexCount = vertexCount, Positions = positions, Normals = normals,
        Uvs = uvs, Uvs2 = uvs2, Colors = colors, Indices = indices, Meshlets = meshlets,
      };
    }

    private static int Stride(uint slot) => (int)((slot >> 4) & 0xF) * 2;

    private static float[] ReadFloats(ReadOnlySpan<byte> s, int count)
    {
      var f = new float[count];
      for (int i = 0; i < count; i++) f[i] = BinaryPrimitives.ReadSingleLittleEndian(s.Slice(i * 4));
      return f;
    }

    /// <summary>
    /// The index buffer: u16 meshlet count, u16, u16 triangle count, u16, u32 vertex reference count; per meshlet 16
    /// bytes (u16 bounds data x2, u16 first vertex reference, u16 first triangle, 8 more bytes of culling data); the
    /// triangles (u32 each: three 7-bit indices into the meshlet's vertex references); the vertex references (u16).
    /// </summary>
    private static (int[] indices, int vertexCount, int meshlets) ReadMeshlets(ReadOnlySpan<byte> ib)
    {
      // (the meshlet count's word has bit 31 set in every file seen)
      int meshlets = (int)(BinaryPrimitives.ReadUInt32LittleEndian(ib) & 0xFFFF);
      int triangles = (int)BinaryPrimitives.ReadUInt32LittleEndian(ib.Slice(4));
      int references = (int)BinaryPrimitives.ReadUInt32LittleEndian(ib.Slice(8));
      if (triangles < 0 || references < 0 || triangles > 1 << 24 || references > 1 << 24)
        throw new InvalidDataException("Index buffer counts not understood.");
      int triangleBase = 12 + meshlets * 16, referenceBase = triangleBase + triangles * 4;
      if (meshlets == 0 || triangles == 0 || referenceBase + references * 2 > ib.Length)
        throw new InvalidDataException("Index buffer layout not understood.");
      var indices = new int[triangles * 3];
      int maxVertex = -1;
      // The meshlets' first vertex reference and first triangle are 16-bit: in large geometries they wrap
      // round past 65535 (they only grow, so a smaller value means one more turn).
      var firstRefs = new int[meshlets + 1];
      var firstTris = new int[meshlets + 1];
      for (int m = 0, refTurns = 0, triTurns = 0, lastRef = 0, lastTri = 0; m < meshlets; m++)
      {
        var rec = ib.Slice(12 + m * 16);
        int r16 = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(4)), t16 = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(6));
        if (r16 < lastRef) refTurns++;
        if (t16 < lastTri) triTurns++;
        lastRef = r16;
        lastTri = t16;
        firstRefs[m] = r16 + refTurns * 65536;
        firstTris[m] = t16 + triTurns * 65536;
      }
      firstRefs[meshlets] = references;
      firstTris[meshlets] = triangles;
      for (int m = 0; m < meshlets; m++)
      {
        int firstRef = firstRefs[m], firstTri = firstTris[m], endRef = firstRefs[m + 1], endTri = firstTris[m + 1];
        int local = endRef - firstRef;
        for (int t = firstTri; t < endTri && t < triangles; t++)
        {
          uint w = BinaryPrimitives.ReadUInt32LittleEndian(ib.Slice(triangleBase + t * 4));
          for (int k = 0; k < 3; k++)
          {
            int li = (int)((w >> (7 * k)) & 0x7F);
            if (li >= local) throw new InvalidDataException($"Meshlet {m}: vertex {li} of {local}.");
            int vi = BinaryPrimitives.ReadUInt16LittleEndian(ib.Slice(referenceBase + (firstRef + li) * 2));
            indices[t * 3 + k] = vi;
            if (vi > maxVertex) maxVertex = vi;
          }
        }
      }
      return (indices, maxVertex + 1, meshlets);
    }

    /// <summary>
    /// Positions: 8 bytes per vertex at the stream, quantized in the box given at the buffer's +0x60 (three floats:
    /// the minimum per component), +0x6C (k: which axis the third component is) and +0x70 (three scales). The first two
    /// components have 24 bits (u16 at +2 / +4 shifted left 8, their low bytes in the u16 at +0: high byte for the first,
    /// low byte for the second), the third 16 bits (u16 at +6). The other two axes: k = 2: component 1 x, component 2 y;
    /// k = 1: z, x; k = 0: z, y (not y, z: checked on 86 files against the drawables' bounding boxes, 35 of 35 geometries
    /// with k = 0 fit only this way; baller8_hi's rear driveshaft stood upright through the floor before).
    /// </summary>
    private static float[] ReadPositions(ReadOnlySpan<byte> v, int offset, int count, uint format)
    {
      if (offset < 0 || format != 0x42) throw new InvalidDataException($"Position stream format {format:X2} not understood.");
      float m0 = BinaryPrimitives.ReadSingleLittleEndian(v.Slice(0x60)), m1 = BinaryPrimitives.ReadSingleLittleEndian(v.Slice(0x64)),
            m2 = BinaryPrimitives.ReadSingleLittleEndian(v.Slice(0x68));
      int k = (int)BinaryPrimitives.ReadUInt32LittleEndian(v.Slice(0x6C));
      float s0 = BinaryPrimitives.ReadSingleLittleEndian(v.Slice(0x70)), s1 = BinaryPrimitives.ReadSingleLittleEndian(v.Slice(0x74)),
            s2 = BinaryPrimitives.ReadSingleLittleEndian(v.Slice(0x78));
      if ((uint)k > 2) throw new InvalidDataException("Position axis order " + k + " not understood.");
      int a1 = k == 2 ? 0 : 2, a2 = k == 1 ? 0 : 1;
      var p = new float[count * 3];
      for (int i = 0; i < count; i++)
      {
        var e = v.Slice(offset + i * 8, 8);
        uint lo = BinaryPrimitives.ReadUInt16LittleEndian(e);
        uint c1 = ((uint)BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(2)) << 8) | (lo >> 8);
        uint c2 = ((uint)BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(4)) << 8) | (lo & 0xFF);
        uint c3 = BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(6));
        p[i * 3 + a1] = m0 + c1 * s0;
        p[i * 3 + a2] = m1 + c2 * s1;
        p[i * 3 + k] = m2 + c3 * s2;
      }
      return p;
    }

    /// <summary>
    /// Normals, 4 bytes per vertex, three 10-bit fields (value / 511.5 - 1) and 2 bits. Format 0x27: x, y, z.
    /// Format 0x21: an octahedral normal in the first two fields (the third and the 2 bits: the tangent).
    /// </summary>
    private static float[] ReadNormals(ReadOnlySpan<byte> s, int count, bool octahedral)
    {
      var n = new float[count * 3];
      for (int i = 0; i < count; i++)
      {
        uint w = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(i * 4));
        float x = (w & 1023) / 511.5f - 1, y = ((w >> 10) & 1023) / 511.5f - 1, z = ((w >> 20) & 1023) / 511.5f - 1;
        if (octahedral)
        {
          z = 1 - Math.Abs(x) - Math.Abs(y);
          if (z < 0)
          {
            float ox = x;
            x = (1 - Math.Abs(y)) * (ox >= 0 ? 1 : -1);
            y = (1 - Math.Abs(ox)) * (y >= 0 ? 1 : -1);
          }
        }
        float len = MathF.Sqrt(x * x + y * y + z * z);
        if (len > 1e-6f) { x /= len; y /= len; z /= len; } else { x = 0; y = 0; z = 1; }
        n[i * 3] = x; n[i * 3 + 1] = y; n[i * 3 + 2] = z;
      }
      return n;
    }

    /// <summary>Texture coordinates: format 0x28 two signed 16-bit numbers / 8192, format 0x42 two floats.</summary>
    private static float[]? ReadUvs(ReadOnlySpan<byte> v, uint slot, int offset, int count)
    {
      int format = (int)(slot & 0xFF);
      if (offset < 0 || (format != 0x28 && format != 0x42)) return null;
      var uv = new float[count * 2];
      for (int i = 0; i < count; i++)
      {
        if (format == 0x28)
        {
          uv[i * 2] = BinaryPrimitives.ReadInt16LittleEndian(v.Slice(offset + i * 4)) / 8192f;
          uv[i * 2 + 1] = BinaryPrimitives.ReadInt16LittleEndian(v.Slice(offset + i * 4 + 2)) / 8192f;
        }
        else
        {
          uv[i * 2] = BinaryPrimitives.ReadSingleLittleEndian(v.Slice(offset + i * 8));
          uv[i * 2 + 1] = BinaryPrimitives.ReadSingleLittleEndian(v.Slice(offset + i * 8 + 4));
        }
      }
      return uv;
    }

    // ── reading ────────────────────────────────────────────────────────

    private sealed class Reader
    {
      public readonly byte[] System, Graphics;
      public Reader(byte[] system, byte[] graphics) { System = system; Graphics = graphics; }

      private void Check(int at, int n)
      {
        if (at < 0 || at + n > System.Length) throw new InvalidDataException($"Offset 0x{at:X} outside the system section.");
      }
      public ushort U16(int at) { Check(at, 2); return BinaryPrimitives.ReadUInt16LittleEndian(System.AsSpan(at)); }
      public uint U32(int at) { Check(at, 4); return BinaryPrimitives.ReadUInt32LittleEndian(System.AsSpan(at)); }
      public ulong U64(int at) { Check(at, 8); return BinaryPrimitives.ReadUInt64LittleEndian(System.AsSpan(at)); }
      public float F32(int at) { Check(at, 4); return BinaryPrimitives.ReadSingleLittleEndian(System.AsSpan(at)); }

      public bool TryPtr(int at, out int offset)
      {
        offset = 0;
        if (at < 0 || at + 8 > System.Length) return false;
        ulong v = BinaryPrimitives.ReadUInt64LittleEndian(System.AsSpan(at));
        if (v < SystemBase || v >= SystemBase + (ulong)System.Length) return false;
        offset = (int)(v - SystemBase);
        return true;
      }

      public int Ptr(int at) => TryPtr(at, out int o) ? o : throw new InvalidDataException($"No system pointer at 0x{at:X}.");

      public int GfxPtr(int at)
      {
        ulong v = U64(at);
        if (v < GraphicsBase || v >= GraphicsBase + (ulong)Graphics.Length) throw new InvalidDataException($"No graphics pointer at 0x{at:X}.");
        return (int)(v - GraphicsBase);
      }

      public string CString(int at)
      {
        int end = at;
        while (end < System.Length && System[end] != 0 && end - at < 512) end++;
        return Encoding.UTF8.GetString(System, at, end - at);
      }
    }
  }
}
