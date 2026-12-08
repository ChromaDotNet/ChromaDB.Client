using System.Text.Json;
using ChromaDB.Client.Models;
using NUnit.Framework;

namespace ChromaDB.Client.Tests;

// The settings of a new collection on the server: applied where the server applies them, an error where it would ignore them.
[TestFixture]
public class CollectionSettingsServerTests : ChromaTestsBase
{
	static readonly ChromaEmbeddingFunctionReference OpenAi = ChromaEmbeddingFunctionReference.Known("openai", new Dictionary<string, object> { ["model_name"] = "text-embedding-3-small", ["api_key_env_var"] = "OPENAI_API_KEY" });

	// Chroma 1.0.6 and later report the configuration; the earlier versions take the "hnsw:" metadata without telling.
	[Test]
	public async Task HnswSettings()
	{
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var name = $"collection{Random.Shared.Next()}";
		var definition = new ChromaCollectionDefinition(name)
		{
			Configuration = new() { Space = ChromaSpace.Cosine, Hnsw = new() { EfConstruction = 150, EfSearch = 120, MaxNeighbors = 20, ResizeFactor = 1.5, SyncThreshold = 2000 } },
		};
		if (DistributedChroma)
		{
			await Assert.ThatAsync(() => client.CreateCollectionAsync(definition), Throws.InstanceOf<ChromaException>().With.Message.Contains("SPANN"));
			Assert.That(await client.CollectionExistsAsync(name), Is.False);
			return;
		}
		var collection = await client.CreateCollectionAsync(definition);
		Assert.That(collection.Space, Is.EqualTo(ChromaSpace.Cosine));
		if (ConfigurationSpaceReported)
		{
			var hnsw = collection.ConfigurationJson!.Value.GetProperty("hnsw");
			Assert.That((hnsw.GetProperty("ef_construction").GetInt32(), hnsw.GetProperty("ef_search").GetInt32(), hnsw.GetProperty("max_neighbors").GetInt32(),
				hnsw.GetProperty("resize_factor").GetDouble(), hnsw.GetProperty("sync_threshold").GetInt32()), Is.EqualTo((150, 120, 20, 1.5, 2000)));
		}
	}

	// Chroma rejects 100.0 for the HNSW settings that are integers: a whole double goes as an integer.
	[Test]
	public async Task WholeDoublesInTheHnswMetadata()
	{
		if (DistributedChroma)
		{
			Assert.Ignore("Distributed Chroma, Chroma Cloud included, has no HNSW index.");
		}
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var collection = await client.CreateCollectionAsync(new ChromaCollectionDefinition($"collection{Random.Shared.Next()}")
		{
			Metadata = new Dictionary<string, object> { ["hnsw:construction_ef"] = 100.0, ["hnsw:M"] = 16.0, ["hnsw:resize_factor"] = 2.0 },
		});
		Assert.That(Convert.ToInt64(collection.Metadata!["hnsw:construction_ef"]), Is.EqualTo(100));
		if (ConfigurationSpaceReported)
		{
			var hnsw = collection.ConfigurationJson!.Value.GetProperty("hnsw");
			Assert.That((hnsw.GetProperty("ef_construction").GetInt32(), hnsw.GetProperty("max_neighbors").GetInt32(), hnsw.GetProperty("resize_factor").GetDouble()), Is.EqualTo((100, 16, 2.0)));
		}
	}

	// The index comes from the answer of the server: a server that creates a SPANN index keeps the settings, as Chroma Cloud does; one
	// that creates an HNSW index instead, as a single Chroma server does, makes the client refuse the collection and delete it.
	[Test]
	public async Task SpannSettings()
	{
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var name = $"collection{Random.Shared.Next()}";
		var definition = new ChromaCollectionDefinition(name) { Configuration = new() { Space = ChromaSpace.Cosine, Spann = new() { SearchNprobe = 32, WriteNprobe = 16 } } };
		if (DistributedChroma)
		{
			AssertSpannSettings(await client.CreateCollectionAsync(definition));
			return;
		}
		Assume.That(IsChroma0 || NewConfigurationApplied, "Chroma 1.0.0 to 1.0.5 report no configuration: the client cannot tell that they ignore the SPANN settings.");
		if (IsChroma0)
		{
			await Assert.ThatAsync(() => client.CreateCollectionAsync(definition), Throws.InstanceOf<ChromaException>().With.Message.Contains("1.0.0"));
			Assert.That(await client.CollectionExistsAsync(name), Is.False);
			return;
		}
		// Its own HttpClient, to read the answer: the collection it keeps is deleted here, not by the fixture.
		var created = new CreatedIndex();
		using var httpClient = new HttpClient(created);
		var reading = new ChromaClient(BaseConfigurationOptions, httpClient);
		ChromaCollection? collection = null;
		ChromaException? refused = null;
		try
		{
			collection = await reading.CreateCollectionAsync(definition);
		}
		catch (ChromaException ex)
		{
			refused = ex;
		}
		switch (created.Index)
		{
			case "spann":
				Assert.That(refused, Is.Null);
				await reading.DeleteCollectionAsync(name);
				AssertSpannSettings(collection!);
				break;
			case "hnsw":
				Assert.That(refused, Is.InstanceOf<ChromaException>().With.Message.Contains("HNSW"));
				Assert.That(await reading.CollectionExistsAsync(name), Is.False);
				break;
			default:
				Assert.Fail($"The server answered with no SPANN or HNSW index: {created.Index ?? "no collection"}.");
				break;
		}
	}

	static void AssertSpannSettings(ChromaCollection collection)
	{
		var spann = collection.ConfigurationJson!.Value.GetProperty("spann");
		Assert.That((spann.GetProperty("space").GetString(), spann.GetProperty("search_nprobe").GetInt32(), spann.GetProperty("write_nprobe").GetInt32()), Is.EqualTo(("cosine", 32, 16)));
	}

	// The index of the configuration the server answers a new collection with: "spann", "hnsw", or what else it has.
	sealed class CreatedIndex() : DelegatingHandler(new HttpClientHandler())
	{
		public string? Index { get; private set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var response = await base.SendAsync(request, cancellationToken);
			if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.TrimEnd('/').EndsWith("/collections", StringComparison.Ordinal) && response.IsSuccessStatusCode)
			{
				using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
				Index = body.RootElement.TryGetProperty("configuration_json", out var configuration) && configuration.ValueKind == JsonValueKind.Object
					? string.Join(",", configuration.EnumerateObject().Where(x => x.Name is "spann" or "hnsw" && x.Value.ValueKind == JsonValueKind.Object).Select(x => x.Name))
					: null;
			}
			return response;
		}
	}

	[Test]
	public async Task EmbeddingFunction()
	{
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var definition = new ChromaCollectionDefinition($"collection{Random.Shared.Next()}") { Configuration = new() { Space = ChromaSpace.InnerProduct, EmbeddingFunction = OpenAi } };
		if (IsChroma0)
		{
			await Assert.ThatAsync(() => client.CreateCollectionAsync(definition), Throws.InstanceOf<ChromaException>().With.Message.Contains("1.0.0"));
			return;
		}
		var collection = await client.CreateCollectionAsync(definition);
		Assert.That(collection.Space, Is.EqualTo(ChromaSpace.InnerProduct));
		if (ChromaCloud || ConfigurationSpaceReported)
		{
			Assert.That(collection.ConfigurationJson!.Value.GetProperty("embedding_function").GetProperty("name").GetString(), Is.EqualTo("openai"));
		}
	}

	[Test]
	public async Task ModifyTheEmbeddingFunction()
	{
		Assume.That(ChromaCloud || NewConfigurationApplied, "Chroma 1.0.6 and later apply a new configuration.");
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var collection = await client.CreateCollectionAsync($"collection{Random.Shared.Next()}");
		await client.GetCollectionClient(collection).ModifyConfigurationAsync(new ChromaCollectionConfigurationUpdate { EmbeddingFunction = OpenAi });
		var configuration = (await client.GetCollectionAsync(collection.Name)).ConfigurationJson!.Value;
		Assert.That(configuration.GetProperty("embedding_function").GetProperty("name").GetString(), Is.EqualTo("openai"));
	}

	// A BM25 index added with ifSupported: distributed Chroma, the engine behind Chroma Cloud, on Chroma Cloud and when the options name
	// it, and the servers that declare sparse vector indexes create the collection with it, every other server without it, as it
	// rejects them. SupportsSparseVectorIndexes says which before, in both methods, the synchronous one with a request of its own.
	[Test]
	public async Task Bm25IndexIfSupported()
	{
		Assert.That(new ChromaClient(BaseConfigurationOptions, HttpClient).SupportsSparseVectorIndexes(), Is.EqualTo(SparseVectorIndexesSupported));
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		Assert.That(await client.SupportsSparseVectorIndexesAsync(), Is.EqualTo(SparseVectorIndexesSupported));
		var created = await client.CreateCollectionAsync(new ChromaCollectionDefinition($"collection{Random.Shared.Next()}")
		{
			Configuration = new() { Space = ChromaSpace.Cosine },
			Schema = new ChromaCollectionSchema().WithBm25Index(ChromaSearchKeys.Document, ifSupported: true),
		});
		Assert.That(created.FindBm25Index(ChromaSearchKeys.Document), SparseVectorIndexesSupported ? Is.Not.Null : Is.Null);
		var collection = client.GetCollectionClient(created);
		await collection.AddAsync(new ChromaRecords(["a"]) { Embeddings = [new([1f, 0f])], Documents = ["apple pie"] });
		Assert.That((await collection.GetAsync(include: ChromaGetInclude.Documents)).Single().Document, Is.EqualTo("apple pie"));
	}

	// Chroma 1.3.0 and later apply the indexes of a schema.
	[Test]
	public async Task IndexesOfTheSchema()
	{
		Assume.That(SchemaApplied, "Chroma 1.3.0 and later apply a schema.");
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var schema = new ChromaCollectionSchema()
			.WithoutIndex(ChromaSchemaIndex.StringInverted, "title")
			.WithoutIndex(ChromaSchemaIndex.IntInverted)
			.WithoutIndex(ChromaSchemaIndex.FullTextSearch);
		var read = (await client.CreateCollectionAsync(new ChromaCollectionDefinition($"collection{Random.Shared.Next()}") { Schema = schema })).SchemaJson!.Value;
		Assert.That(Enabled(read.GetProperty("keys").GetProperty("title").GetProperty("string").GetProperty("string_inverted_index")), Is.False);
		Assert.That(Enabled(read.GetProperty("defaults").GetProperty("int").GetProperty("int_inverted_index")), Is.False);
		Assert.That(Enabled(read.GetProperty("keys").GetProperty("#document").GetProperty("string").GetProperty("fts_index")), Is.False);
		Assert.That(Enabled(read.GetProperty("defaults").GetProperty("float").GetProperty("float_inverted_index")), Is.True);
	}

	// A filter on a key without its index is rejected; the full-text search index turned off is kept by Chroma 1.3.0 to 1.5.0.
	[Test]
	public async Task FiltersWithoutTheirIndex()
	{
		Assume.That(SchemaApplied, "Chroma 1.3.0 and later apply a schema.");
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var schema = new ChromaCollectionSchema().WithoutIndex(ChromaSchemaIndex.StringInverted, "title").WithoutIndex(ChromaSchemaIndex.IntInverted).WithoutIndex(ChromaSchemaIndex.FullTextSearch);
		var collection = client.GetCollectionClient(await client.CreateCollectionAsync(new ChromaCollectionDefinition($"collection{Random.Shared.Next()}") { Schema = schema }));
		await collection.AddAsync(new ChromaRecords(["a", "b"])
		{
			Embeddings = [new([1f, 0f]), new([0f, 1f])],
			Documents = ["apple pie", "banana split"],
			Metadatas = [new Dictionary<string, object> { ["title"] = "x", ["n"] = 1, ["other"] = "x" }, new Dictionary<string, object> { ["title"] = "y", ["n"] = 2, ["other"] = "y" }],
		});
		Assert.That((await collection.GetAsync(where: ChromaWhereOperator.Equal("other", "x"))).Select(x => x.Id), Is.EqualTo(new[] { "a" }));
		await Assert.ThatAsync(() => collection.GetAsync(where: ChromaWhereOperator.Equal("title", "x")), Throws.InstanceOf<ChromaException>().With.Message.Contains("indexing is disabled"));
		await Assert.ThatAsync(() => collection.GetAsync(where: ChromaWhereOperator.Equal("n", 1)), Throws.InstanceOf<ChromaException>().With.Message.Contains("indexing is disabled"));
		if (FullTextSearchOffApplied)
		{
			await Assert.ThatAsync(() => collection.GetAsync(whereDocument: ChromaWhereDocumentOperator.Contains("apple")), Throws.InstanceOf<ChromaException>().With.Message.Contains("FTS indexing is disabled"));
		}
		else
		{
			Assert.That((await collection.GetAsync(whereDocument: ChromaWhereDocumentOperator.Contains("apple"))).Select(x => x.Id), Is.EqualTo(new[] { "a" }));
		}
	}

	// Distributed Chroma, the engine behind Chroma Cloud, takes SPANN settings in the configuration, next to a sparse vector index in the
	// schema.
	[Test]
	public async Task SettingsOfDistributedChroma()
	{
		Assume.That(DistributedChroma, Is.True, "The test is for distributed Chroma, the engine behind Chroma Cloud.");
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var collection = await client.CreateCollectionAsync(new ChromaCollectionDefinition($"collection{Random.Shared.Next()}")
		{
			Configuration = new() { Space = ChromaSpace.Cosine, Spann = new() { SearchNprobe = 32, NreplicaCount = 4, SearchRngEpsilon = 8, NumSamplesKmeans = 500 } },
			Schema = new ChromaCollectionSchema().WithSparseVectorIndex("doc_bm25", bm25: true),
		});
		Assert.That(collection.SparseVectorIndexes.Single().Algorithm, Is.EqualTo(ChromaSparseIndexAlgorithm.Wand));
		var schema = collection.SchemaJson!.Value;
		var spann = schema.GetProperty("keys").GetProperty("#embedding").GetProperty("float_list").GetProperty("vector_index").GetProperty("config").GetProperty("spann");
		Assert.That((spann.GetProperty("search_nprobe").GetInt32(), spann.GetProperty("nreplica_count").GetInt32(), spann.GetProperty("search_rng_epsilon").GetDouble(), spann.GetProperty("num_samples_kmeans").GetInt32()),
			Is.EqualTo((32, 4, 8.0, 500)));
		Assert.That(collection.Space, Is.EqualTo(ChromaSpace.Cosine));
	}

	// A customer-managed key of Google Cloud KMS in the schema, which is kept also when it does not exist.
	[Test]
	public async Task CustomerManagedKey()
	{
		Assume.That(DistributedChroma, Is.True, "The test is for distributed Chroma, the engine behind Chroma Cloud.");
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		const string key = "projects/p/locations/us/keyRings/r/cryptoKeys/k";
		var collection = await client.CreateCollectionAsync(new ChromaCollectionDefinition($"collection{Random.Shared.Next()}") { Schema = new ChromaCollectionSchema().WithGcpCmek(key) });
		Assert.That(collection.SchemaJson!.Value.GetProperty("cmek").GetProperty("gcp").GetString(), Is.EqualTo(key));
	}

	// MaxScore in the schema, which distributed Chroma and VecturaDB keep. Chroma Cloud keeps it only for the tenants that have it: on the
	// others the test is inconclusive.
	[Test]
	public async Task MaxScoreSparseIndex()
	{
		Assume.That(SparseVectorIndexesSupported, Is.True, "The server has no sparse vector indexes.");
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var definition = new ChromaCollectionDefinition($"collection{Random.Shared.Next()}") { Schema = new ChromaCollectionSchema().WithSparseVectorIndex("doc_bm25", ChromaSparseIndexAlgorithm.MaxScore, bm25: true) };
		ChromaCollection collection;
		try
		{
			collection = await client.CreateCollectionAsync(definition);
		}
		catch (ChromaException ex) when (ex.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Forbidden)
		{
			Assert.Inconclusive($"The tenant does not have MaxScore: {ex.Message}");
			return;
		}
		Assert.That(collection.SparseVectorIndexes.Single().Algorithm, Is.EqualTo(ChromaSparseIndexAlgorithm.MaxScore));
	}

	// Chroma 0.5.1 and later send the dimension, set by the first write.
	[Test]
	public async Task Dimension()
	{
		var client = new ChromaClient(BaseConfigurationOptions, HttpClient);
		var collection = await client.CreateCollectionAsync($"collection{Random.Shared.Next()}");
		Assert.That(collection.Dimension, Is.Null);
		await client.GetCollectionClient(collection).AddAsync(["a"], embeddings: [new([1f, 0f, 0.5f])]);
		var read = await client.GetCollectionAsync(collection.Name);
		Assert.That(read.Dimension, CollectionDimensionReported ? Is.EqualTo(3) : Is.Null);
		Assert.That(read.Version, CollectionDimensionReported ? Is.Not.Null : Is.Null);
	}

	static bool Enabled(JsonElement index) => index.GetProperty("enabled").GetBoolean();
}
