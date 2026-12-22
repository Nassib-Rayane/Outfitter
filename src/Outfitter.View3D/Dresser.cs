using System.Collections.Concurrent;
using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Outfitter.Core;
using Outfitter.Core.World;
using Outfitter.View3D.Drawing;
using Outfitter.View3D.Meshes;

namespace Outfitter.View3D;

/// <summary>One armor of an outfit, as worn.</summary>
/// <param name="Mod">The MO2 mod the armor's record comes from.</param>
/// <param name="MeshMod">The MO2 mod whose mesh the game shows, when it is another one.</param>
/// <param name="Problem">Why it does not show, or not entirely.</param>
public sealed record WornPiece(FormKey Armor, string Name, ModSource? Mod, string? MeshMod, string? Problem);

public sealed record DressedNpc(Scene Scene, IReadOnlyList<WornPiece> Pieces, bool Random, string? Note)
{
    /// <summary>Everything that would not show in game either: missing meshes, missing textures.</summary>
    public required IReadOnlyList<string> Problems { get; init; }
}

/// <summary>
/// Puts an outfit on an NPC the way the game does: the addon made for its race, one addon per part
/// of the body, the bare skin where nothing covers it, and the textures the records put on the meshes.
/// </summary>
public sealed class Dresser(Setup setup)
{
    private readonly Assets _assets = new(setup);
    private readonly ConcurrentDictionary<string, Skeleton?> _skeletons = new(StringComparer.OrdinalIgnoreCase);

    public Assets Assets => _assets;

    private sealed record Layer(AddonRecord Addon, AddonModel Model, int Piece, bool IsSkin);

    /// <param name="draw">Which of the outfits a leveled list allows; 0 shows every piece.</param>
    /// <param name="largest">Side of the largest texture used, in pixels.</param>
    public DressedNpc Dress(FormKey outfit, NpcRecord wearer, int level, int draw, int largest, CancellationToken stop = default)
    {
        var world = setup.World;
        // A line can hand any outfit to any NPC, a child included: those are never shown.
        if (!IsAdult(setup.Layers.Races.GetValueOrDefault(wearer.Race)))
            return new(new Scene([]), [], false, "Only adults are shown in 3D.") { Problems = [] };
        var problems = new List<string>();
        var random = false;
        var armors = new List<ArmorRecord>();
        if (setup.Layers.Outfits.TryGetValue(outfit, out var record))
        {
            var chance = draw == 0 ? null : new Random(draw);
            foreach (var item in record.Items) Collect(item, 0, chance);
        }
        if (setup.Layers.Missing.TryGetValue(outfit, out var missing)) problems.Add($"{missing.Length} of its pieces do not exist: {string.Join(", ", missing.Take(3))}{(missing.Length > 3 ? "..." : "")}");

        if (armors.Count == 0)
            return new(new Scene([]), [], random, record is null ? "This outfit does not exist." : random ? "This draw of its leveled lists gives nothing." : "This outfit is empty: the NPC wears nothing.") { Problems = problems };

        var race = setup.Layers.Races.GetValueOrDefault(wearer.Race);
        var names = new string?[armors.Count];
        var meshMods = new string?[armors.Count];
        var layers = new List<Layer>();
        uint taken = 0;
        for (int i = 0; i < armors.Count; i++)
        {
            var armor = armors[i];
            if ((armor.Slots & taken) != 0)
            {
                names[i] = "not worn: another piece takes the same place";
                continue;
            }
            taken |= armor.Slots;
            int before = layers.Count;
            layers.AddRange(Fitting(armor, race, wearer).Select(a => new Layer(a, Of(a, wearer.Female), i, false)));
            if (layers.Count == before) names[i] = "has no model for this race";
        }
        var skins = world.Armors.TryGetValue(wearer.Skin.IsNull ? race?.Skin ?? default : wearer.Skin, out var body)
            ? Fitting(body, race, wearer).Select(a => new Layer(a, Of(a, wearer.Female), -1, true)).ToList() : [];
        layers.AddRange(skins);

        // Each part of the body shows one addon: a piece before the skin, then the one that asks for it most.
        var owner = new Layer?[32];
        foreach (var layer in layers)
        {
            for (int slot = 0; slot < 32; slot++)
            {
                if ((layer.Addon.Slots & 1u << slot) == 0) continue;
                if (owner[slot] is not { } now || (now.IsSkin && !layer.IsSkin) || (now.IsSkin == layer.IsSkin && layer.Model.Priority > now.Model.Priority)) owner[slot] = layer;
            }
        }

        var bones = SkeletonOf(race, wearer.Female);
        var parts = new ConcurrentBag<(int Order, Part Part)>();
        var found = new ConcurrentBag<(int Piece, string Problem)>();
        Parallel.For(0, layers.Count + 1, new ParallelOptions { CancellationToken = stop }, i =>
        {
            if (i == layers.Count)
            {
                AddFace(i);
                return;
            }
            var layer = layers[i];
            if (layer.Addon.Slots != 0 && !owner.Contains(layer)) return;
            if (layer.Model.Mesh is not { Length: > 0 } path)
            {
                if (!layer.IsSkin) found.Add((layer.Piece, "has no mesh for this sex"));
                return;
            }
            var (mesh, thin, file, error) = Load(path, layer.Model.Weighted);
            if (mesh is null)
            {
                found.Add((layer.Piece, $"{file}: {error}"));
                return;
            }
            if (layer.Piece >= 0 && _assets.Find(file) is { } source) meshMods[layer.Piece] ??= source.Mod;
            var pose = bones?.Pose(mesh);
            foreach (var shape in mesh.Shapes)
            {
                var triangles = Visible(shape, layer);
                if (triangles.Length == 0 || shape.Material.Alpha <= 0 || IsPrivate(shape)) continue;
                var other = thin?.Shapes.FirstOrDefault(s => s.Name == shape.Name && s.Positions.Length == shape.Positions.Length);
                parts.Add((i * 1000 + shape.Index, Make(mesh, shape, other, wearer.Weight / 100, pose, triangles, layer)));
            }
        });

        foreach (var (piece, problem) in found.Distinct().OrderBy(f => f.Piece).ThenBy(f => f.Problem, StringComparer.OrdinalIgnoreCase))
        {
            if (piece < 0) problems.Add($"Body: {problem}");
            else names[piece] = names[piece] is { } known ? $"{known}; {problem}" : problem;
        }
        var pieces = armors.Select((a, i) =>
        {
            var mod = setup.SourceOf(a.Key);
            return new WornPiece(a.Key, a.Name is { Length: > 0 } name ? name : a.EditorId ?? a.Key.ToString(), mod, meshMods[i] == mod?.Name ? null : meshMods[i], names[i]);
        }).ToList();
        return new(new Scene([.. parts.OrderBy(p => p.Order).Select(p => p.Part)]), pieces, random, null) { Problems = problems };

        void Collect(FormKey item, int depth, Random? chance)
        {
            if (depth > 12 || armors.Count > 40) return;
            if (world.Armors.TryGetValue(item, out var armor))
            {
                if (!armors.Contains(armor)) armors.Add(armor);
                return;
            }
            if (!world.ItemLists.TryGetValue(item, out var list)) return;
            random |= list.ChanceNone > 0;
            if (chance is not null && chance.Next(100) < list.ChanceNone) return;
            var open = list.Entries.Where(e => e.Level <= level).ToList();
            if (open.Count == 0) open = [.. list.Entries.Where(e => e.Level == list.Entries.Min(x => x.Level))];
            if (open.Count == 0) return;
            if (list.UseAll)
            {
                foreach (var entry in open) Collect(entry.Form, depth + 1, chance);
                return;
            }
            // Without this flag, only the entries of the highest level within reach count.
            if (!list.AllBelow) open.RemoveAll(e => e.Level < open.Max(x => x.Level));
            random |= open.Select(e => e.Form).Distinct().Count() > 1;
            Collect(open[chance?.Next(open.Count) ?? 0].Form, depth + 1, chance);
        }

        void AddFace(int order)
        {
            var face = wearer.FaceOf;
            string name = $"{face.ModKey.FileName}\\{face.ID:X8}";
            var (mesh, error) = _assets.Mesh($@"meshes\actors\character\facegendata\facegeom\{name}.nif");
            if (mesh is null)
            {
                if (error != "not found") found.Add((-1, $"face: {error}"));
                return;
            }
            var tint = _assets.Texture($@"textures\actors\character\facegendata\facetint\{name}.dds", largest).Texture;
            var pose = bones?.Pose(mesh);
            foreach (var shape in mesh.Shapes)
            {
                // Hair, ears and the like give way to what covers their slot: 131 is the hair of slot 31.
                int part = shape.Parts.Length > 0 ? shape.Parts[0] : 0;
                if (part is >= 130 and < 162 && owner[part - 130] is { IsSkin: false }) continue;
                parts.Add((order * 1000 + shape.Index, Make(mesh, shape, null, 0, pose, shape.Triangles, null, tint)));
            }
        }

        // The triangles of the body parts this addon has to itself.
        int[] Visible(Shape shape, Layer layer)
        {
            if (shape.Parts.Length == 0 || layer.Addon.Slots == 0) return shape.Triangles;
            if (Array.TrueForAll(shape.Parts, Shows)) return shape.Triangles;
            var kept = new List<int>(shape.Triangles.Length);
            for (int i = 0; i < shape.Parts.Length; i++)
                if (Shows(shape.Parts[i])) kept.AddRange(shape.Triangles.AsSpan(i * 3, 3));
            return [.. kept];

            bool Shows(ushort part)
            {
                int slot = part is >= 130 and < 162 ? part - 130 : part - 30;
                return slot is < 0 or >= 32 || owner[slot] == layer;
            }
        }

        Part Make(Mesh mesh, Shape shape, Shape? thin, float weight, Matrix4x4[]? pose, int[] triangles, Layer? layer, Textures.Texture? faceTint = null)
        {
            var positions = shape.Positions;
            var normals = shape.Normals;
            if (thin is not null && weight < 0.999f)
            {
                positions = [.. positions.Select((p, i) => Vector3.Lerp(thin.Positions[i], p, weight))];
                if (normals.Length > 0 && thin.Normals.Length == normals.Length) normals = [.. normals.Select((n, i) => Vector3.Lerp(thin.Normals[i], n, weight))];
            }
            if (normals.Length == 0) normals = Part.SmoothNormals(positions, shape.Triangles);
            (positions, normals) = Place(shape, positions, normals, pose);
            var suit = layer is not null && IsBody(shape) ? Trunk(shape, mesh) : null;
            var (uvs, colors) = (shape.Uvs, shape.Colors);
            if (suit is not null) (positions, normals, uvs, colors, triangles, suit) = Mannequin.Iron(new(positions, normals, uvs, colors, triangles, suit));

            var textures = (string?[])shape.Material.Textures.Clone();
            bool isSkin = shape.Material.ShaderType == Material.SkinTint;
            int piece = layer?.Piece ?? -1;
            if (layer is not null)
            {
                // By name; by number when the mesh was remade since and has no shape of that name.
                var swap = Array.Find(layer.Model.Swaps, s => s.Shape.Equals(shape.Name, StringComparison.OrdinalIgnoreCase))
                           ?? Array.Find(layer.Model.Swaps, s => s.Index == shape.Index && !mesh.Shapes.Any(o => o.Name.Equals(s.Shape, StringComparison.OrdinalIgnoreCase)));
                if (swap is not null) Put(swap.TextureSet, textures);
                else if (isSkin && SkinFor(textures[0]) is { } set) Put(set, textures);
            }
            bool isFace = shape.Material.ShaderType == Material.Face;
            var tone = wearer.SkinTone is { } rgb ? new Vector3(rgb >> 16 & 0xFF, rgb >> 8 & 0xFF, rgb & 0xFF) / 255f : (Vector3?)null;
            return new Part
            {
                Name = shape.Name, Positions = positions, Normals = normals, Uvs = uvs, Colors = colors, Triangles = triangles, Material = shape.Material,
                Diffuse = Texture(textures[0], piece, true), Normal = Texture(textures[1], piece, false),
                Specular = shape.Material.ModelSpaceNormals || isSkin || isFace ? Texture(textures[7], piece, false) : null,
                EnvironmentMask = shape.Material.ReflectsSurroundings ? Texture(textures[5], piece, false) : null,
                FaceTint = isFace ? faceTint : null,
                Suit = suit,
                Tint = isSkin ? tone ?? shape.Material.Tint : isFace ? null : shape.Material.Tint,
            };
        }

        FormKey? SkinFor(string? texture)
        {
            // Armors that show skin point at the usual textures, or at ones only their author had.
            if (texture is null || (!texture.Contains(@"actors\character", StringComparison.OrdinalIgnoreCase) && _assets.Find(Assets.TexturePath(texture)) is not null)) return null;
            int slot = Path.GetFileName(texture).Contains("hand", StringComparison.OrdinalIgnoreCase) ? 3 : 2;
            var from = skins.FirstOrDefault(s => (s.Addon.Slots & 1u << slot) != 0);
            return from is null || from.Model.SkinTextures.IsNull ? null : from.Model.SkinTextures;
        }

        void Put(FormKey set, string?[] textures)
        {
            if (!world.TextureSets.TryGetValue(set, out var with)) return;
            // The record lists them in another order than meshes do.
            (textures[0], textures[1], textures[2], textures[3], textures[4], textures[5], textures[6], textures[7]) =
                (with[0], with[1], with[3] ?? with[2], with[4], with[5], with[2], with[6], with[7]);
        }

        Textures.Texture? Texture(string? path, int piece, bool matters)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string full = Assets.TexturePath(path);
            var (texture, error) = _assets.Texture(full, largest);
            if (texture is null && matters) found.Add((piece, $"texture {full}: {error}"));
            return texture;
        }
    }

    /// <summary>Not a child, by the race's flag or by its name; a race that is not known is not trusted.</summary>
    internal static bool IsAdult(RaceRecord? race) => race is { Child: false } && race.EditorId?.Contains("child", StringComparison.OrdinalIgnoreCase) != true;

    private static readonly string[] PrivateParts = ["vagina", "anus", "penis", "genital", "schlong", "pubic", "labia", "scrotum", "pussy"];
    private static readonly string[] LimbBones = ["thigh", "calf", "knee", "foot", "toe", "upperarm", "forearm", "elbow", "hand", "finger", "thumb", "neck", "head"];

    /// <summary>Body details no outfit is about.</summary>
    private static bool IsPrivate(Shape shape) =>
        Array.Exists(PrivateParts, w => shape.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || shape.Material.Textures[0]?.Contains(w, StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>
    /// How much of each vertex is not plainly an arm, a leg, the neck or the head. Bodies bring bones
    /// of their own: one that is not known counts as the trunk, so that it is covered.
    /// </summary>
    internal static float[] Trunk(Shape shape, Mesh mesh)
    {
        var result = new float[shape.Positions.Length];
        Array.Fill(result, 1);
        if (shape.Skin is not { } skin) return result;
        var limb = skin.Bones.Select(b => b >= 0 && Array.Exists(LimbBones, t => mesh.Nodes[b].Name.Contains(t, StringComparison.OrdinalIgnoreCase))).ToArray();
        for (int i = 0; i < skin.Weights.Length; i++) if (limb.Length > 0 && limb[skin.Of[i]]) result[i / 4] -= skin.Weights[i];
        return result;
    }

    /// <summary>Whether a shape is bare body, whatever its shader says.</summary>
    private static bool IsBody(Shape shape) =>
        shape.Material.ShaderType == Material.SkinTint
        || (shape.Material.Textures[0] is { } path && path.Contains(@"actors\character", StringComparison.OrdinalIgnoreCase) && path.Contains("body", StringComparison.OrdinalIgnoreCase));

    private static AddonModel Of(AddonRecord addon, bool female)
    {
        var (own, other) = female ? (addon.Female, addon.Male) : (addon.Male, addon.Female);
        return own.Mesh is { Length: > 0 } || other.Mesh is not { Length: > 0 } ? own : own with { Mesh = other.Mesh, Swaps = other.Swaps, Weighted = other.Weighted };
    }

    private IEnumerable<AddonRecord> Fitting(ArmorRecord armor, RaceRecord? race, NpcRecord wearer) =>
        armor.Addons.Select(a => setup.World.Addons.GetValueOrDefault(a)).OfType<AddonRecord>()
            .Where(a => a.Races.Contains(wearer.Race) || (race is { ArmorRace.IsNull: false } && a.Races.Contains(race.ArmorRace)));

    /// <summary>A mesh and, when it comes in two builds, the thin one.</summary>
    private (Mesh? Mesh, Mesh? Thin, string File, string? Error) Load(string path, bool weighted)
    {
        string file = Assets.MeshPath(path);
        string end = file.Length > 6 ? file[^6..].ToLowerInvariant() : "";
        if (!weighted || end is not ("_0.nif" or "_1.nif"))
        {
            var (only, error) = _assets.Mesh(file);
            return (only, null, file, error);
        }
        var (heavy, why) = _assets.Mesh(file[..^6] + "_1.nif");
        var (thin, whyThin) = _assets.Mesh(file[..^6] + "_0.nif");
        return heavy is not null ? (heavy, thin, file[..^6] + "_1.nif", null) : (thin, null, file[..^6] + "_0.nif", why ?? whyThin);
    }

    private Skeleton? SkeletonOf(RaceRecord? race, bool female)
    {
        string? path = (female ? race?.FemaleSkeleton : race?.Skeleton) ?? race?.Skeleton;
        path ??= female ? @"actors\character\character assets female\skeleton_female.nif" : @"actors\character\character assets\skeleton.nif";
        return _skeletons.GetOrAdd(Assets.MeshPath(path), p => _assets.Mesh(p).Mesh is { } mesh ? new Skeleton(mesh) : null);
    }

    /// <summary>Vertices where the bones carry them.</summary>
    private static (Vector3[] Positions, Vector3[] Normals) Place(Shape shape, Vector3[] positions, Vector3[] normals, Matrix4x4[]? pose)
    {
        var (to, turned) = (new Vector3[positions.Length], new Vector3[positions.Length]);
        if (shape.Skin is not { } skin || pose is null)
        {
            for (int i = 0; i < to.Length; i++) (to[i], turned[i]) = (Vector3.Transform(positions[i], shape.ToRoot), Unit(Vector3.TransformNormal(normals[i], shape.ToRoot)));
            return (to, turned);
        }
        var bones = new Matrix4x4[skin.Bones.Length];
        for (int b = 0; b < bones.Length; b++) bones[b] = skin.Bones[b] < 0 ? skin.ToBone[b] : skin.ToBone[b] * pose[skin.Bones[b]];
        for (int i = 0; i < to.Length; i++)
        {
            Vector3 place = default, direction = default;
            float total = 0;
            for (int k = i * 4; k < i * 4 + 4; k++)
            {
                float weight = skin.Weights[k];
                if (weight <= 0) continue;
                ref var bone = ref bones[skin.Of[k]];
                place += Vector3.Transform(positions[i], bone) * weight;
                direction += Vector3.TransformNormal(normals[i], bone) * weight;
                total += weight;
            }
            (to[i], turned[i]) = total > 0 ? (place / total, Unit(direction)) : (Vector3.Transform(positions[i], shape.ToRoot), normals[i]);
        }
        return (to, turned);

        static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitZ;
    }
}
