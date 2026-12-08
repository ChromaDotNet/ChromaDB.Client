namespace ChromaDB.Client.Models;

/// <summary>
/// The algorithm of a sparse vector index, <c>algorithm</c> in the schema of the collection.
/// </summary>
public enum ChromaSparseIndexAlgorithm
{
	/// <summary>
	/// WAND, <c>wand</c>, the default.
	/// </summary>
	Wand,
	/// <summary>
	/// MaxScore, <c>max_score</c>: distributed Chroma, the engine behind Chroma Cloud, and VecturaDB keep it in the schema, as Chroma Cloud did for
	/// the tenants that had it.
	/// </summary>
	MaxScore,
}
