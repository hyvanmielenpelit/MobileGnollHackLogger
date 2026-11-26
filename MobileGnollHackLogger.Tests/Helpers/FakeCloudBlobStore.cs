using System.Collections.Concurrent;
using MobileGnollHackLogger.Areas.API;

namespace MobileGnollHackLogger.Tests.Helpers;

/// <summary>
/// An in-memory <see cref="ICloudBlobStore"/>: containers, blobs for listings, and fake SAS URLs of the form
/// <c>https://fake.blob.example/&lt;container&gt;/&lt;escaped name&gt;?sig=fake</c>. Records every container creation and
/// every grant.
/// </summary>
public sealed class FakeCloudBlobStore : ICloudBlobStore
{
    /// <summary>A continuation token the fake refuses as Azure refuses a malformed one.</summary>
    public const string RejectedContinuationToken = "rejected-token";

    private readonly ConcurrentDictionary<string, ConcurrentBag<CloudBlobItem>> _containers = new(StringComparer.Ordinal);

    public bool IsConfigured { get; set; } = true;

    public int MaxContainersPerArea { get; set; } = 32;

    /// <summary>Every container the server created, with the account name it gave.</summary>
    public ConcurrentQueue<(string Container, string UserName)> CreatedContainers { get; } = new();

    /// <summary>Every grant: the container, the blob names and the access.</summary>
    public ConcurrentQueue<(string Container, IReadOnlyList<string> BlobNames, CloudAccess Access)> Grants { get; } = new();

    public void AddContainer(string container) => _containers.TryAdd(container, new ConcurrentBag<CloudBlobItem>());

    public void AddBlob(string container, string name, long length = 10)
    {
        var blobs = _containers.GetOrAdd(container, _ => new ConcurrentBag<CloudBlobItem>());
        var time = new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
        blobs.Add(new CloudBlobItem(name, length, time, time));
    }

    public bool HasContainer(string container) => _containers.ContainsKey(container);

    public Task<bool> ContainerExistsAsync(CloudArea area, uint versionCompat, CancellationToken ct = default) =>
        Task.FromResult(_containers.ContainsKey(CloudPathRules.ContainerName(area, versionCompat)));

    public Task<CreateOutcome> EnsureContainerAsync(CloudArea area, uint versionCompat, string userName, CancellationToken ct = default)
    {
        lock (_containers)
        {
            string name = CloudPathRules.ContainerName(area, versionCompat);
            if (_containers.ContainsKey(name))
            {
                return Task.FromResult(CreateOutcome.Existed);
            }
            if (_containers.Keys.Count(c => CloudPathRules.IsContainerOfArea(area, c)) >= MaxContainersPerArea)
            {
                return Task.FromResult(CreateOutcome.CapReached);
            }
            _containers[name] = new ConcurrentBag<CloudBlobItem>();
            CreatedContainers.Enqueue((name, userName));
            return Task.FromResult(CreateOutcome.Created);
        }
    }

    public Task<CloudFlatListing> ListFlatAsync(string container, string prefix, int max, CancellationToken ct = default)
    {
        var matching = Blobs(container).Where(b => b.Name.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        return Task.FromResult(new CloudFlatListing(matching.Take(max).ToList(), matching.Count > max));
    }

    public Task<CloudHierarchyPage> ListHierarchyPageAsync(string container, string prefix, string? continuationToken, int pageSize,
        CancellationToken ct = default)
    {
        if (continuationToken == RejectedContinuationToken)
        {
            throw new CloudStorageException("Listing blobs by folder failed: Azure Storage answered 400 OutOfRangeInput.", isBadRequest: true);
        }

        var items = new List<CloudHierarchyItem>();
        var folders = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var blob in Blobs(container).Where(b => b.Name.StartsWith(prefix, StringComparison.Ordinal)))
        {
            int slash = blob.Name.IndexOf('/', prefix.Length);
            if (slash >= 0)
            {
                folders.Add(blob.Name[..(slash + 1)]);
            }
            else
            {
                items.Add(new CloudHierarchyItem(false, blob.Name, blob.Length, blob.CreatedOn, blob.LastModified));
            }
        }
        items.InsertRange(0, folders.Select(f => new CloudHierarchyItem(true, f, 0, null, null)));
        return Task.FromResult(new CloudHierarchyPage(items.Take(pageSize).ToList(), items.Count > pageSize ? "next" : null));
    }

    public Task<CloudSasGrant> CreateSasUrisAsync(string container, IReadOnlyCollection<string> blobNames, CloudAccess access,
        CancellationToken ct = default)
    {
        Grants.Enqueue((container, blobNames.ToList(), access));
        var urls = blobNames.ToDictionary(n => n,
            n => new Uri("https://fake.blob.example/" + container + "/" + string.Join("/", n.Split('/').Select(Uri.EscapeDataString)) + "?sig=fake"),
            StringComparer.Ordinal);
        return Task.FromResult(new CloudSasGrant(urls, DateTimeOffset.UtcNow.AddMinutes(15)));
    }

    private IEnumerable<CloudBlobItem> Blobs(string container) =>
        _containers.TryGetValue(container, out var blobs) ? blobs.OrderBy(b => b.Name, StringComparer.Ordinal) : [];
}
