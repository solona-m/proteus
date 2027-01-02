using System.Collections.Generic;
using System.Numerics;

namespace Proteus.Services.HairFlow;

/// <summary>Combed hair directions, as <see cref="HairFlowWriter"/> needs them. Arrays are indexed like
/// <see cref="ModelParts.Positions"/>.</summary>
/// <param name="Data">What the model stored before.</param>
/// <param name="Meshes">The meshes that may be combed.</param>
/// <param name="Set">Which vertices were combed; only these are written.</param>
/// <param name="Direction">The directions now.</param>
/// <param name="Seed">What the rest of a mesh that stored none is given.</param>
internal sealed record HairFlowEdit(HairFlowData Data, IReadOnlySet<int> Meshes, bool[] Set, Vector3[] Direction, Vector3[] Seed);
