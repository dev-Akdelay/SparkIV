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
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using RageLib.FileSystem;
using RageLib.GtaVI.Models;
using RageLib.GtaVI.Pc;
using RageLib.GtaVI.Textures;
using RageLib.Textures;
using SparkIV.WinUI.Model;
using File = RageLib.FileSystem.Common.File;

namespace SparkIV.WinUI.Viewers
{
  public sealed partial class ModelScene
  {
    /// <summary>
    /// A GTA VI drawable (.zdr / .pdr), drawable dictionary (.zdd / .pdd) or fragment (.zft / .pft) as a scene:
    /// each drawable with its levels of detail, its meshes, and the textures its shaders name, taken from the
    /// game's texture pools (data\ttdb\*.ttpf) by their asset keys.
    /// </summary>
    internal static ModelScene FromGtaVI(File file, byte[] data)
    {
      if (!Rpf9Resource.TryOpen(data, out byte code, out var system, out var graphics))
        throw new InvalidDataException("This is not a GTA VI resource.");
      var drawables = Rpf9DrawableReader.Read(code, system.Span, graphics.Span);
      var scene = new ModelScene(Path.GetFileNameWithoutExtension(file.Name), new List<TextureFile>());
      scene.SourceFiles.Add(file);
      var pools = GtaVITexturePools.ForGame();
      string[] lodNames = LodNames.Split('|');
      // a vehicle body (fragment with wheel bones): its wheels are separate models, added below
      var wheelPlan = code == Rpf9DrawableReader.FragmentCode && drawables.Count == 1 ? PlanGtaVIWheels(file, drawables[0]) : null;
      foreach (var drawable in drawables)
      {
        // one material per shader: its colour texture (the first sRGB one), else the first that can be found
        int firstMaterial = scene.Materials.Count;
        for (int s = 0; s < drawable.Shaders.Count; s++)
        {
          scene.Materials.Add(scene.CreateGtaVIMaterial(drawable.Shaders[s], pools));
        }
        int levels = drawable.Lods.Count(l => l.Count > 0);
        string drawableName = drawable.Name.Length > 0 ? drawable.Name : Path.GetFileNameWithoutExtension(file.Name);
        var parent = drawables.Count == 1 && wheelPlan == null ? scene.Root : scene.Root.Add(new ModelPart(drawableName,
          levels + (levels == 1 ? " level of detail" : " levels of detail"), ""));
        bool first = true;
        for (int lod = 0; lod < 4; lod++)
        {
          var meshes = drawable.Lods[lod];
          if (meshes.Count == 0) continue;
          var lodNode = parent.Add(new ModelPart("LOD " + lod + " · " + lodNames[lod],
            meshes.Count + (meshes.Count == 1 ? " mesh, " : " meshes, ") + meshes.Sum(m => m.TriangleCount).ToString("N0") + " triangles", "") { Lod = lod });
          foreach (var mesh in meshes)
          {
            int material = mesh.ShaderIndex >= 0 && mesh.ShaderIndex < drawable.Shaders.Count ? firstMaterial + mesh.ShaderIndex : -1;
            foreach (int id in scene.AddGtaVIMesh(mesh, material))
            {
              string shader = material >= 0 ? scene.Materials[material].Shader : "";
              lodNode.Add(new ModelPart("Mesh " + (lodNode.Children.Count + 1),
                shader + " · " + (scene.Meshes[id].Indices.Length / 3).ToString("N0") + " triangles", "") { MeshId = id });
            }
          }
          lodNode.Initialize(first);
          first = false;
        }
      }
      if (wheelPlan != null)
      {
        scene.AddGtaVIWheels(wheelPlan, pools);
      }
      scene.Root.SettleParents();
      return scene;
    }

    /// <summary>The "Wheels" node of a GTA VI vehicle (shown by default, the viewer's Wheels button), or null.</summary>
    internal ModelPart? WheelsPart { get; private set; }

    private sealed record GtaVIWheelPlan(List<Rpf9Bone> Bones, Rpf9Drawable? Rim, Rpf9Drawable? Tyre, string RimName, string TyreName,
      float[] Radius, float[] Width, bool Measured);

    /// <summary>
    /// What a vehicle's wheels are: its wheel bones (wheel_lf, wheel_rr, wheel_lm1 ...), the rim and tyre its
    /// vehicleinfo names first (GtaVIVehicleWheels), and their size, measured on the vehicle's far version
    /// ("baller8.zft" next to "baller8_hi.zft"), which has its wheels in its own mesh: the radius is the wheel
    /// bone's height above the lowest point under it, the width the tyre's extent across. Null for anything else.
    /// </summary>
    private static GtaVIWheelPlan? PlanGtaVIWheels(File file, Rpf9Drawable body)
    {
      var bones = body.Bones.Where(b => Regex.IsMatch(b.Name, @"^wheel_[lr][fmr]\d?$", RegexOptions.IgnoreCase)).ToList();
      if (bones.Count == 0) return null;
      string stem = Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant();
      string ext = Path.GetExtension(file.Name);
      string vehicle = Regex.Replace(stem, "_(hi|mid)$", "");
      var siblings = file.ParentDirectory?.OfType<File>().ToList() ?? new List<File>();
      // only the detailed bodies (baller8_hi, baller8_mid): the far version (baller8) has its wheels in its own mesh
      if (vehicle == stem) return null;
      var wheels = GtaVIVehicleWheels.ForGame();
      if (wheels == null || !wheels.HasModels) return null;
      var (rimFile, tyreFile) = wheels.SetFor(vehicle);
      rimFile ??= wheels.Model("rim_uni_steel_002");
      tyreFile ??= wheels.Model("tyre_car_001");
      var rim = ReadGtaVIDrawable(rimFile);
      var tyre = ReadGtaVIDrawable(tyreFile);
      if (rim == null && tyre == null) return null;

      // size per wheel, from the far version's mesh where there is one
      var radius = new float[bones.Count];
      var width = new float[bones.Count];
      // the far version: by name, or (where its name isn't known) by its path hash
      string folder = "";
      for (var d = file.ParentDirectory; d?.ParentDirectory != null; d = d.ParentDirectory) folder = d.Name + "/" + folder;
      string hashed = Rpf9NameDictionary.Hash(folder + vehicle).ToString("X16") + ext;
      var far = ReadGtaVIDrawable(siblings.FirstOrDefault(f => f.Name.Equals(vehicle + ext, StringComparison.OrdinalIgnoreCase)) ??
                                  siblings.FirstOrDefault(f => f.Name.Equals(hashed, StringComparison.OrdinalIgnoreCase)));
      var farMesh = far?.Lods.FirstOrDefault(l => l.Count > 0);
      bool measured = false;
      for (int i = 0; i < bones.Count; i++)
      {
        var w = bones[i].Position;
        bool middle = Math.Abs(w[0]) < 0.2f;
        // without the far version: an estimate from the body's lowest point (its wheel arches end above the ground)
        radius[i] = Math.Clamp(w[2] - body.Bounds[2] + 0.2f, 0.25f, 0.8f);
        width[i] = middle ? 0.35f * radius[i] : 0.7f * radius[i];
        if (far == null || farMesh == null) continue;
        // the far version stands on the ground: its lowest point (bounding box) is where the tyres touch it
        float r = w[2] - far.Bounds[2];
        if (r < 0.15f || r > 1.5f) continue;
        // a wheel on the middle line (motorbikes) is measured round its own x; the others on their side only
        bool Beside(float x) => middle ? Math.Abs(x - w[0]) < 0.25f : Math.Sign(x) == Math.Sign(w[0]) && Math.Abs(x) >= Math.Abs(w[0]) * 0.5f;
        float inner = float.MaxValue, outer = float.MinValue;
        foreach (var mesh in farMesh)
        {
          var p = mesh.Positions;
          for (int v = 0; v + 2 < p.Length; v += 3)
          {
            if (!Beside(p[v]) || Math.Abs(p[v + 1] - w[1]) > 0.25f || p[v + 2] > w[2] - 0.6f * r) continue;
            float x = middle ? p[v] : Math.Abs(p[v]);
            inner = Math.Min(inner, x);
            outer = Math.Max(outer, x);
          }
        }
        radius[i] = r;
        float wd = outer - inner;
        float most = middle ? 0.45f * r : 0.9f * r;
        width[i] = wd >= 0.06f && wd <= most ? wd : (middle ? 0.35f : 0.7f) * r;
        measured = true;
      }
      return new GtaVIWheelPlan(bones, rim, tyre, rimFile != null ? Path.GetFileNameWithoutExtension(rimFile.Name) : "",
        tyreFile != null ? Path.GetFileNameWithoutExtension(tyreFile.Name) : "", radius, width, measured);
    }

    private static Rpf9Drawable? ReadGtaVIDrawable(File? file)
    {
      if (file == null) return null;
      try
      {
        var data = file.GetData();
        if (!Rpf9Resource.TryOpen(data, out byte code, out var system, out var graphics)) return null;
        var list = Rpf9DrawableReader.Read(code, system.Span, graphics.Span);
        return list.Count > 0 ? list[0] : null;
      }
      catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException)
      {
        return null;
      }
    }

    /// <summary>
    /// The wheels as meshes: rim and tyre (made to one size: the tyre's outer radius and width are read from its
    /// bounds) scaled to the planned radius and width, the right-hand ones turned round the vertical axis (the
    /// models face −x, the left side's outside), and put at each wheel bone.
    /// </summary>
    private void AddGtaVIWheels(GtaVIWheelPlan plan, GtaVITexturePools? pools)
    {
      var tyreBounds = plan.Tyre?.Bounds ?? plan.Rim!.Bounds;
      float outer = new[] { -tyreBounds[1], tyreBounds[4], -tyreBounds[2], tyreBounds[5] }.Max();
      float across = tyreBounds[3] - tyreBounds[0];
      if (outer <= 0.01f || across <= 0.01f) return;
      var models = new List<(Rpf9Drawable drawable, int firstMaterial)>();
      foreach (var model in new[] { plan.Rim, plan.Tyre })
      {
        if (model == null) continue;
        int first = Materials.Count;
        foreach (var shader in model.Shaders) Materials.Add(CreateGtaVIMaterial(shader, pools));
        models.Add((model, first));
      }
      string detail = string.Join(" · ", new[] { plan.RimName, plan.TyreName }.Where(n => n.Length > 0)) +
                      (plan.Measured ? "" : " · size estimated");
      var node = Root.Add(new ModelPart("Wheels", detail, ""));
      for (int i = 0; i < plan.Bones.Count; i++)
      {
        var bone = plan.Bones[i];
        float s = plan.Radius[i] / outer, sx = plan.Width[i] / across;
        bool right = bone.Position[0] > 0.2f;
        var wheelNode = node.Add(new ModelPart(bone.Name, (plan.Radius[i] * 2).ToString("0.00") + " m × " + plan.Width[i].ToString("0.00") + " m", ""));
        foreach (var (drawable, firstMaterial) in models)
        {
          var meshes = drawable.Lods.FirstOrDefault(l => l.Count > 0);
          if (meshes == null) continue;
          foreach (var mesh in meshes)
          {
            var placed = PlaceGtaVIMesh(mesh, bone, s, sx, right);
            int material = mesh.ShaderIndex >= 0 && mesh.ShaderIndex < drawable.Shaders.Count ? firstMaterial + mesh.ShaderIndex : -1;
            foreach (int id in AddGtaVIMesh(placed, material))
            {
              wheelNode.Add(new ModelPart("Mesh " + (wheelNode.Children.Count + 1),
                (material >= 0 ? Materials[material].Shader : "") + " · " + (Meshes[id].Indices.Length / 3).ToString("N0") + " triangles", "") { MeshId = id });
            }
          }
        }
      }
      node.Initialize(true);
      WheelsPart = node;
    }

    private static Rpf9Mesh PlaceGtaVIMesh(Rpf9Mesh mesh, Rpf9Bone bone, float s, float sx, bool right)
    {
      var a = bone.Axes;
      var at = bone.Position;
      float flip = right ? -1 : 1;
      var positions = new float[mesh.Positions.Length];
      for (int v = 0; v + 2 < positions.Length; v += 3)
      {
        float x = mesh.Positions[v] * sx * flip, y = mesh.Positions[v + 1] * s * flip, z = mesh.Positions[v + 2] * s;
        positions[v] = at[0] + a[0] * x + a[1] * y + a[2] * z;
        positions[v + 1] = at[1] + a[3] * x + a[4] * y + a[5] * z;
        positions[v + 2] = at[2] + a[6] * x + a[7] * y + a[8] * z;
      }
      float[]? normals = null;
      if (mesh.Normals != null)
      {
        normals = new float[mesh.Normals.Length];
        for (int v = 0; v + 2 < normals.Length; v += 3)
        {
          float x = mesh.Normals[v] / sx * flip, y = mesh.Normals[v + 1] / s * flip, z = mesh.Normals[v + 2] / s;
          float len = MathF.Sqrt(x * x + y * y + z * z);
          if (len > 0) { x /= len; y /= len; z /= len; }
          normals[v] = a[0] * x + a[1] * y + a[2] * z;
          normals[v + 1] = a[3] * x + a[4] * y + a[5] * z;
          normals[v + 2] = a[6] * x + a[7] * y + a[8] * z;
        }
      }
      return new Rpf9Mesh
      {
        ShaderIndex = mesh.ShaderIndex, VertexCount = mesh.VertexCount, Positions = positions, Normals = normals,
        Uvs = mesh.Uvs, Uvs2 = mesh.Uvs2, Colors = mesh.Colors, Indices = mesh.Indices, Meshlets = mesh.Meshlets,
      };
    }

    /// <summary>A mesh of the drawable as one or more scene meshes (at most 65,536 vertices each).</summary>
    private IEnumerable<int> AddGtaVIMesh(Rpf9Mesh mesh, int material)
    {
      if (mesh.VertexCount <= 65536)
      {
        yield return AddGtaVIPart(mesh, material, mesh.Positions, mesh.Normals, mesh.Uvs, mesh.Indices.Select(i => (ushort)i).ToArray(), mesh.VertexCount);
        yield break;
      }
      // larger: split by triangles, each piece with its own vertices
      int t = 0;
      while (t < mesh.Indices.Length)
      {
        var map = new Dictionary<int, int>();
        var indices = new List<ushort>();
        while (t < mesh.Indices.Length && map.Count <= 65536 - 3)
        {
          for (int k = 0; k < 3; k++)
          {
            int v = mesh.Indices[t + k];
            if (!map.TryGetValue(v, out int n)) map[v] = n = map.Count;
            indices.Add((ushort)n);
          }
          t += 3;
        }
        var old = new int[map.Count];
        foreach (var pair in map) old[pair.Value] = pair.Key;
        float[] Pick(float[] src, int width)
        {
          var dst = new float[old.Length * width];
          for (int i = 0; i < old.Length; i++) Array.Copy(src, old[i] * width, dst, i * width, width);
          return dst;
        }
        yield return AddGtaVIPart(mesh, material, Pick(mesh.Positions, 3), mesh.Normals != null ? Pick(mesh.Normals, 3) : null,
          mesh.Uvs != null ? Pick(mesh.Uvs, 2) : null, indices.ToArray(), old.Length);
      }
    }

    private int AddGtaVIPart(Rpf9Mesh mesh, int material, float[] positions, float[]? normals, float[]? uvs, ushort[] indices, int vertices)
    {
      var scene = new SceneMesh(Meshes.Count, material, positions, normals, uvs, indices, new int[vertices]);
      Meshes.Add(scene);
      return scene.Id;
    }

    private SceneMaterial CreateGtaVIMaterial(Rpf9Shader shader, GtaVITexturePools? pools)
    {
      string? knownName = Rpf9ShaderNames.Find(shader.NameHash);
      string shaderName = knownName ?? "shader_" + shader.NameHash.ToString("x8");
      string? textureName = null, key = null;
      if (pools != null)
      {
        // The colour texture: the diffuse slot's. Vehicles and peds name a placeholder there (not in any pool: the
        // paint colour or the ped's variation texture comes at run time), then the mesh stays untextured. Shaders
        // without a diffuse slot: the first sRGB texture that isn't a normal map.
        var found = shader.Textures.Select(t => (t, hit: pools.Find(t.AssetKey))).Where(p => p.hit != null).ToList();
        var pick = found.FirstOrDefault(p => p.t.ParameterHash == Rpf9DrawableReader.DiffuseParameter);
        if (pick.hit == null && !shader.Textures.Any(t => t.ParameterHash == Rpf9DrawableReader.DiffuseParameter))
          pick = found.FirstOrDefault(p => p.hit!.Value.texture.FormatName.Contains("SRGB", StringComparison.OrdinalIgnoreCase) &&
                                           p.t.ParameterHash != Rpf9DrawableReader.NormalParameter);
        // Vehicle shaders (standard_vehicle_2lyr ...): the paint is a placeholder; their base texture (light grey with
        // the badges and markings, parameter 346394ea) shows the rest.
        if (pick.hit == null)
          pick = found.FirstOrDefault(p => p.t.ParameterHash == VehicleBaseParameter &&
                                           p.hit!.Value.texture.FormatName.Contains("SRGB", StringComparison.OrdinalIgnoreCase));
        if (pick.hit is { } hit)
        {
          textureName = pick.t.AssetKey.ToString("x16");
          string source = Path.GetFileName(hit.pool.Path);
          key = Materials.Count + ".png";
          try
          {
            Textures[key] = GtaVITexturePools.Png(hit.pool, hit.texture, 1024);
            TextureList.Add(new SceneTexture(textureName, source, null) { IsUsed = true });
          }
          catch (Exception)
          {
            key = null;
          }
        }
        else if (shader.Textures.FirstOrDefault(t => t.ParameterHash == Rpf9DrawableReader.DiffuseParameter) is { AssetKey: not 0 } diffuse &&
                 diffuse.NameHash != Rpf9DrawableReader.PlaceholderTexture)
        {
          MissingTextures.Add(diffuse.AssetKey.ToString("x16"));
        }
      }
      // How it is drawn, by the shader's name: decals (dirt, posters, litter laid over the room's surfaces) and
      // see-through shaders blend by the texture's alpha, cut-out ones drop see-through texels.
      bool cutout = Rpf9ShaderNames.IsCutout(knownName);
      bool blend = !cutout && (Rpf9ShaderNames.IsDecal(knownName) || Rpf9ShaderNames.IsAlpha(knownName));
      // An untextured paint (the placeholder; the colour is the vehicle's, chosen at run time): a neutral grey.
      bool paint = key == null && shader.Textures.Any(t => t.ParameterHash == Rpf9DrawableReader.DiffuseParameter &&
                                                          t.NameHash == Rpf9DrawableReader.PlaceholderTexture);
      return new SceneMaterial(Materials.Count, shaderName, textureName, key, false)
      {
        Blend = blend,
        Cutout = cutout,
        Emissive = Rpf9ShaderNames.IsEmissive(knownName) && key != null,
        Color = paint ? new[] { 0.55f, 0.56f, 0.58f } : null,
      };
    }

    /// <summary>The base texture of vehicle shaders (light grey, with badges and markings), used where the paint is a placeholder.</summary>
    private const uint VehicleBaseParameter = 0x346394EA;
  }

  /// <summary>
  /// The texture pools (.ttpf) of the GTA VI install the archives were opened from, indexed by the asset keys
  /// shaders name their textures by. Built once (opening every pool's catalog), on first use.
  /// </summary>
  internal sealed class GtaVITexturePools
  {
    private static readonly object Gate = new();
    private static GtaVITexturePools? s_pools;
    private static string? s_root;

    private readonly Dictionary<ulong, (TtpfPool pool, int index)> _byKey = new();

    /// <summary>The pools of the game folder (the executable's), or null when no GTA VI archive was opened.</summary>
    public static GtaVITexturePools? ForGame()
    {
      string? exe = GtaVIFileSystem.LoadedExecutable;
      if (string.IsNullOrEmpty(exe))
      {
        string? env = Environment.GetEnvironmentVariable("RPF9_EXE");
        exe = !string.IsNullOrEmpty(env) && System.IO.File.Exists(env) ? env : null;
      }
      string? root = exe != null ? Path.GetDirectoryName(exe) : null;
      if (root == null || !Directory.Exists(root)) return null;
      lock (Gate)
      {
        if (s_pools != null && string.Equals(s_root, root, StringComparison.OrdinalIgnoreCase)) return s_pools;
        var pools = new GtaVITexturePools();
        foreach (string path in Directory.EnumerateFiles(root, "*.ttpf", SearchOption.AllDirectories))
        {
          try
          {
            var pool = TtpfPool.Open(path);
            foreach (var t in pool.Textures)
            {
              if (t.CanExtract) pools._byKey.TryAdd(t.AssetKey, (pool, t.Index));
            }
          }
          catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { /* a pool SparkIV can't read */ }
        }
        s_pools = pools;
        s_root = root;
        return pools;
      }
    }

    public int Count => _byKey.Count;

    public (TtpfPool pool, TtpfTexture texture)? Find(ulong key) =>
      _byKey.TryGetValue(key, out var hit) ? (hit.pool, hit.pool.Textures[hit.index]) : null;

    /// <summary>A pool texture as PNG, the largest level no wider or higher than <paramref name="maxSize"/>.</summary>
    public static byte[] Png(TtpfPool pool, TtpfTexture texture, int maxSize)
    {
      var dds = DdsImage.Open(pool.CreateDds(texture.Index));
      int level = 0;
      while (level + 1 < dds.Mips && Math.Max(dds.GetWidth(level), dds.GetHeight(level)) > maxSize) level++;
      int w = dds.GetWidth(level), h = dds.GetHeight(level);
      var bgra = dds.DecodeBgra(level);
      using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
      var bits = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
      try
      {
        for (int y = 0; y < h; y++) Marshal.Copy(bgra, y * w * 4, bits.Scan0 + y * bits.Stride, w * 4);
      }
      finally
      {
        bitmap.UnlockBits(bits);
      }
      using var png = new MemoryStream();
      bitmap.Save(png, ImageFormat.Png);
      return png.ToArray();
    }
  }

  /// <summary>GTA VI models (.zdr), model dictionaries (.zdd) and fragments (.zft), and the PS5 build's (.pdr, .pdd, .pft).</summary>
  internal sealed class GtaVIModelViewer : IViewer
  {
    public object Load(File file, byte[] data) => ModelScene.FromGtaVI(file, data);

    public Microsoft.UI.Xaml.FrameworkElement CreateView(ViewerContext context, object loaded) => new ModelView(context, (ModelScene)loaded);
  }
}
