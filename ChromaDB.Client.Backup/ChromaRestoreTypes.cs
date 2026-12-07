namespace ChromaDB.Client.Backup;

/// <summary>
/// What a restore writes, and what it does with a collection that already exists on the server.
/// </summary>
public sealed class ChromaRestoreOptions
{
	/// <summary>
	/// The names of the collections of the backup to restore; null for all of them.
	/// </summary>
	public IReadOnlyList<string>? Collections { get; init; }

	/// <summary>
	/// What happens to a collection of the backup that exists on the server and is not the same: <c>Fail</c> by default, which writes
	/// nothing to any collection.
	/// </summary>
	public ChromaRestoreExisting Existing { get; init; } = ChromaRestoreExisting.Fail;

	/// <summary>
	/// What happens to each named collection that exists, in place of <c>Existing</c>.
	/// </summary>
	public IReadOnlyDictionary<string, ChromaRestoreExisting>? ExistingByCollection { get; init; }

	/// <summary>
	/// Chooses what happens to each collection that exists and is not the same, when <c>ExistingByCollection</c> does not name it, in
	/// place of <c>Existing</c>: it gets what the comparison found. It is called for each of them after every collection is compared
	/// and before any write, as the copy command of the CLI asks its questions.
	/// </summary>
	public Func<ChromaVerifyCollection, ChromaRestoreExisting>? ChooseExisting { get; init; }

	/// <summary>
	/// The records of one write, from 1 to 300; 100 by default.
	/// </summary>
	public int BatchSize { get; init; } = 100;
}

/// <summary>
/// What a restore does with a collection of the backup that exists on the server and is not the same, as the copy command of the CLI.
/// </summary>
public enum ChromaRestoreExisting
{
	/// <summary>
	/// The restore writes nothing, to any collection, and throws.
	/// </summary>
	Fail,

	/// <summary>
	/// Adds the records that the collection does not have. The records that are different, the records that only the server has, the
	/// metadata and the schema of the collection stay as they are.
	/// </summary>
	Resume,

	/// <summary>
	/// Makes the collection the same as the backup: with another schema or another dimension it is deleted and created again; otherwise
	/// the records that only the server has are deleted, the different ones deleted and added again, the missing ones added, and the
	/// metadata of the collection set. A different record is deleted and added, not upserted: on Chroma 1.0.21 to 1.5.9 an upsert of a
	/// record that exists, with its embedding, can lose a record from the index (KD-49 in docs/COMPATIBILITY.md).
	/// </summary>
	Force,

	/// <summary>
	/// The collection stays as it is, and the other collections are restored.
	/// </summary>
	Skip,
}

/// <summary>
/// What a restore wrote.
/// </summary>
public sealed class ChromaRestoreResult
{
	internal ChromaRestoreResult(IReadOnlyList<ChromaRestoreCollection> collections)
	{
		Collections = collections;
	}

	/// <summary>
	/// The collections of the backup restored.
	/// </summary>
	public IReadOnlyList<ChromaRestoreCollection> Collections { get; }
}

/// <summary>
/// A collection restored.
/// </summary>
public sealed class ChromaRestoreCollection
{
	internal ChromaRestoreCollection(string name, bool created, bool alreadySame, long added, long rewritten, long deleted, long withoutEmbedding, bool skipped = false, string? rejected = null)
	{
		Rejected = rejected;
		Name = name;
		Created = created;
		AlreadySame = alreadySame;
		Added = added;
		Rewritten = rewritten;
		Deleted = deleted;
		WithoutEmbedding = withoutEmbedding;
		Skipped = skipped;
	}

	/// <summary>
	/// Whether the collection exists and is not the same, and stayed as it is, with <c>Skip</c>.
	/// </summary>
	public bool Skipped { get; }

	/// <summary>
	/// The answer of the server that rejected the collection, as a single Chroma server rejects one with sparse vector indexes; null
	/// when the server took it. The restore goes on with the other collections, and at the end throws a <c>ChromaRestoreException</c>.
	/// The counts of a rejected collection are 0: <c>VerifyAsync</c> tells what the server holds of it.
	/// </summary>
	public string? Rejected { get; }

	/// <summary>
	/// The name of the collection.
	/// </summary>
	public string Name { get; }

	/// <summary>
	/// Whether the restore created the collection, new or again with <c>Force</c>.
	/// </summary>
	public bool Created { get; }

	/// <summary>
	/// Whether the collection was already the same on the server, and the restore wrote nothing to it.
	/// </summary>
	public bool AlreadySame { get; }

	/// <summary>
	/// The records added that the collection did not have.
	/// </summary>
	public long Added { get; }

	/// <summary>
	/// The records deleted and added again, as they are in the backup.
	/// </summary>
	public long Rewritten { get; }

	/// <summary>
	/// The records that only the server had, deleted.
	/// </summary>
	public long Deleted { get; }

	/// <summary>
	/// The records of the backup without an embedding, which the server sent as <c>null</c>: not written, as Chroma 1.0.16 and later
	/// take a record only with its embedding.
	/// </summary>
	public long WithoutEmbedding { get; }
}

/// <summary>
/// The error of a restore in which the server rejected collections of the backup, as a single Chroma server rejects those with
/// sparse vector indexes. The restore went on with the other collections: <c>Result</c> has every collection, the rejected ones with
/// the answer of the server in <c>Rejected</c>, and the inner exception is the error of the first collection rejected.
/// </summary>
public sealed class ChromaRestoreException : ChromaException
{
	internal ChromaRestoreException(ChromaRestoreResult result, ChromaException first) : base(Describe(result), first)
	{
		Result = result;
	}

	/// <summary>
	/// Every collection of the restore: the ones written, and the rejected ones with the answer of the server.
	/// </summary>
	public ChromaRestoreResult Result { get; }

	private static string Describe(ChromaRestoreResult result)
	{
		var rejected = result.Collections.Where(x => x.Rejected is not null).ToList();
		return $"The server rejected {rejected.Count} of the {result.Collections.Count} collections, which are not restored, and the restore went on with the others: {string.Join("; ", rejected.Select(x => $"{x.Name}: {x.Rejected}"))}";
	}
}
