using System.Numerics;
using Outfitter.View3D.Meshes;

namespace Outfitter.View3D;

/// <summary>Where each bone stands when an NPC does nothing.</summary>
public sealed class Skeleton
{
    private readonly Dictionary<string, Matrix4x4> _bones = new(StringComparer.OrdinalIgnoreCase);

    public Skeleton(Mesh mesh)
    {
        var worlds = new Matrix4x4[mesh.Nodes.Count];
        for (int i = 0; i < worlds.Length; i++)
        {
            var node = mesh.Nodes[i];  // parents come before their children
            worlds[i] = node.Parent < 0 ? node.Local : node.Local * worlds[node.Parent];
            _bones.TryAdd(node.Name, worlds[i]);
        }
    }

    public int Count => _bones.Count;

    /// <summary>
    /// The nodes of a mesh once it is worn: those the skeleton has go where it says, and those only
    /// the mesh has (strands of hair, skirts) follow their parent.
    /// </summary>
    public Matrix4x4[] Pose(Mesh mesh)
    {
        var worlds = new Matrix4x4[mesh.Nodes.Count];
        for (int i = 0; i < worlds.Length; i++)
        {
            var node = mesh.Nodes[i];
            worlds[i] = _bones.TryGetValue(node.Name, out var bone) ? bone : node.Parent < 0 ? node.Local : node.Local * worlds[node.Parent];
        }
        return worlds;
    }
}
