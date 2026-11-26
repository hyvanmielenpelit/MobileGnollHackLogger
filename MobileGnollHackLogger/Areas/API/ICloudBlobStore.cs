namespace MobileGnollHackLogger.Areas.API
{
    /// <summary>What a SAS URL lets its holder do with one blob.</summary>
    public enum CloudAccess
    {
        Read,
        Write,
        Create,
        Delete
    }

    public enum CreateOutcome
    {
        Created,
        Existed,

        /// <summary>The area already has <c>CloudStorage:MaxContainersPerArea</c> containers; nothing was created.</summary>
        CapReached
    }

    /// <summary>A blob of a flat listing; <see cref="Name"/> is the blob's full name.</summary>
    public sealed record CloudBlobItem(string Name, long Length, DateTimeOffset? CreatedOn, DateTimeOffset? LastModified);

    /// <summary>
    /// An item of a hierarchical listing. A folder has <see cref="IsPrefix"/>, a <see cref="Name"/> ending with
    /// <c>/</c>, length 0 and no times.
    /// </summary>
    public sealed record CloudHierarchyItem(bool IsPrefix, string Name, long Length, DateTimeOffset? CreatedOn,
        DateTimeOffset? LastModified);

    public sealed record CloudFlatListing(IReadOnlyList<CloudBlobItem> Items, bool Truncated);

    /// <summary>One page of a hierarchical listing; <see cref="ContinuationToken"/> is null on the last page.</summary>
    public sealed record CloudHierarchyPage(IReadOnlyList<CloudHierarchyItem> Items, string? ContinuationToken);

    /// <summary>SAS URLs keyed by blob name, and the earliest expiry among them.</summary>
    public sealed record CloudSasGrant(IReadOnlyDictionary<string, Uri> Urls, DateTimeOffset ExpiresOn);

    /// <summary>
    /// A storage call that failed. <see cref="IsBadRequest"/> is set when Azure refused what the caller sent, such as a
    /// continuation token; every other failure is the server's. The message never holds a URL.
    /// </summary>
    public sealed class CloudStorageException : Exception
    {
        public CloudStorageException(string message, bool isBadRequest, Exception? innerException = null)
            : base(message, innerException)
        {
            IsBadRequest = isBadRequest;
        }

        public bool IsBadRequest { get; }
    }

    /// <summary>
    /// The website's access to the storage account of save transfers and replays: container lookup and creation,
    /// listings, and per-blob SAS URLs. Every failure is a <see cref="CloudStorageException"/>.
    /// </summary>
    public interface ICloudBlobStore
    {
        /// <summary>False when the configuration names no storage account; the endpoints then answer 503.</summary>
        bool IsConfigured { get; }

        Task<bool> ContainerExistsAsync(CloudArea area, uint versionCompat, CancellationToken ct = default);

        /// <summary>Creates the container unless it exists or the area is at its cap; <paramref name="userName"/> is logged.</summary>
        Task<CreateOutcome> EnsureContainerAsync(CloudArea area, uint versionCompat, string userName, CancellationToken ct = default);

        /// <summary>At most <paramref name="max"/> blobs under <paramref name="prefix"/>, every level, with whether more exist.</summary>
        Task<CloudFlatListing> ListFlatAsync(string container, string prefix, int max, CancellationToken ct = default);

        /// <summary>One page of the folders and blobs directly under <paramref name="prefix"/>, with delimiter <c>/</c>.</summary>
        Task<CloudHierarchyPage> ListHierarchyPageAsync(string container, string prefix, string? continuationToken, int pageSize,
            CancellationToken ct = default);

        Task<CloudSasGrant> CreateSasUrisAsync(string container, IReadOnlyCollection<string> blobNames, CloudAccess access,
            CancellationToken ct = default);
    }
}
