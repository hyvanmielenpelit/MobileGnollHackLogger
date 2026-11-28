using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Sentry;

namespace MobileGnollHackLogger.Areas.API
{
    /// <summary>
    /// <see cref="ICloudBlobStore"/> over Azure Blob Storage. Outside Development the site signs in as a managed identity
    /// of the machine and signs every SAS with a user delegation key, so no account key or other secret is stored. In
    /// Development a connection string (for Azurite) or the developer's own Visual Studio or Azure CLI sign-in is used.
    /// SAS URLs are credentials: they are never logged, and neither are the messages that could carry one.
    /// </summary>
    public sealed class CloudStorageService : ICloudBlobStore
    {
        private static readonly TimeSpan ContainerSetMaxAge = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan DelegationKeyLifetime = TimeSpan.FromDays(1);
        private static readonly TimeSpan DelegationKeyRefreshMargin = TimeSpan.FromHours(2);
        private static readonly TimeSpan ShortSasLifetime = TimeSpan.FromMinutes(15);

        private readonly BlobServiceClient? _service;
        private readonly bool _signsWithSharedKey;
        private readonly SasProtocol _sasProtocol;
        private readonly TimeSpan _readSasLifetime;
        private readonly TimeSpan _writeSasLifetime;
        private readonly int _maxContainersPerArea;
        private readonly ILogger<CloudStorageService> _logger;

        private readonly SemaphoreSlim _containerLock = new(1, 1);
        private HashSet<string>? _containers;
        private DateTimeOffset _containersFetchedAt;

        private readonly SemaphoreSlim _keyLock = new(1, 1);
        private volatile UserDelegationKey? _delegationKey;

        public CloudStorageService(IConfiguration configuration, IHostEnvironment environment, ILogger<CloudStorageService> logger)
        {
            _logger = logger;
            _readSasLifetime = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("CloudStorage:ReadSasMinutes", 15), 1, 1440));
            _writeSasLifetime = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("CloudStorage:WriteSasMinutes", 60), 1, 1440));
            _maxContainersPerArea = Math.Max(1, configuration.GetValue("CloudStorage:MaxContainersPerArea", 32));
            _sasProtocol = SasProtocol.Https;

            string? connectionString = configuration["CloudStorage:ConnectionString"];
            string? serviceUriText = configuration["CloudStorage:ServiceUri"];
            string? clientId = configuration["CloudStorage:ManagedIdentityClientId"];
            bool isDevelopment = environment.IsDevelopment();

            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                if (isDevelopment)
                {
                    _service = new BlobServiceClient(connectionString);
                    _signsWithSharedKey = true;
                    if (_service.Uri.Scheme == Uri.UriSchemeHttp)
                    {
                        // Azurite serves plain HTTP; its SAS URLs must allow it.
                        _sasProtocol = SasProtocol.HttpsAndHttp;
                    }
                    return;
                }
                _logger.LogError("CloudStorage:ConnectionString is set outside the Development environment and is ignored. "
                    + "Cloud storage signs with a managed identity there; remove the connection string from this host's configuration.");
            }

            if (string.IsNullOrWhiteSpace(serviceUriText))
            {
                _logger.LogWarning("CloudStorage:ServiceUri is not set. The cloud save transfer and replay endpoints answer 503.");
                return;
            }

            if (!Uri.TryCreate(serviceUriText, UriKind.Absolute, out Uri? serviceUri)
                || (serviceUri.Scheme != Uri.UriSchemeHttps && !(isDevelopment && serviceUri.Scheme == Uri.UriSchemeHttp)))
            {
                _logger.LogWarning("CloudStorage:ServiceUri is not an absolute https address. The cloud save transfer and replay endpoints answer 503.");
                return;
            }

            TokenCredential credential = isDevelopment
                ? new ChainedTokenCredential(new VisualStudioCredential(), new AzureCliCredential())
                : new ManagedIdentityCredential(string.IsNullOrWhiteSpace(clientId)
                    ? ManagedIdentityId.SystemAssigned
                    : ManagedIdentityId.FromUserAssignedClientId(clientId.Trim()));
            _service = new BlobServiceClient(serviceUri, credential);
        }

        public bool IsConfigured => _service != null;

        /// <summary>The longest lifetime any SAS gets; a delegation key with less left than this is not used.</summary>
        private TimeSpan LongestSasLifetime =>
            new[] { _readSasLifetime, _writeSasLifetime, ShortSasLifetime }.Max();

        public async Task<bool> ContainerExistsAsync(CloudArea area, uint versionCompat, CancellationToken ct = default)
        {
            string name = CloudPathRules.ContainerName(area, versionCompat);
            return await RunAsync("Looking up a container", isListing: false, async () =>
            {
                await _containerLock.WaitAsync(ct);
                try
                {
                    var containers = await GetContainerSetAsync(ct);
                    return containers.Contains(name);
                }
                finally
                {
                    _containerLock.Release();
                }
            });
        }

        public async Task<CreateOutcome> EnsureContainerAsync(CloudArea area, uint versionCompat, CancellationToken ct = default)
        {
            string name = CloudPathRules.ContainerName(area, versionCompat);
            return await RunAsync("Creating a container", isListing: false, async () =>
            {
                await _containerLock.WaitAsync(ct);
                try
                {
                    var containers = await GetContainerSetAsync(ct);
                    if (containers.Contains(name))
                    {
                        return CreateOutcome.Existed;
                    }

                    int inArea = containers.Count(c => CloudPathRules.IsContainerOfArea(area, c));
                    if (inArea >= _maxContainersPerArea)
                    {
                        _logger.LogWarning("Container {Container} was not created: the area already has {Count} containers, the cap.",
                            name, inArea);
                        SentrySdk.CaptureMessage("Cloud container refused: the area is at its container cap.", scope =>
                        {
                            scope.SetTag("cloud.area", area.ToString());
                            scope.SetExtra("container", name);
                            scope.SetExtra("cap", _maxContainersPerArea);
                        }, SentryLevel.Warning);
                        return CreateOutcome.CapReached;
                    }

                    var created = await Service.GetBlobContainerClient(name)
                        .CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);
                    containers.Add(name);
                    if (created == null || created.Value == null)
                    {
                        return CreateOutcome.Existed;
                    }

                    _logger.LogInformation("Created cloud container {Container}.", name);
                    return CreateOutcome.Created;
                }
                finally
                {
                    _containerLock.Release();
                }
            });
        }

        public async Task<CloudFlatListing> ListFlatAsync(string container, string prefix, int max, CancellationToken ct = default)
        {
            return await RunAsync("Listing blobs", isListing: true, async () =>
            {
                var items = new List<CloudBlobItem>();
                bool truncated = false;
                var containerClient = Service.GetBlobContainerClient(container);
                await foreach (BlobItem blob in containerClient.GetBlobsAsync(new GetBlobsOptions { Prefix = prefix }, ct))
                {
                    if (items.Count >= max)
                    {
                        truncated = true;
                        break;
                    }
                    items.Add(new CloudBlobItem(blob.Name, blob.Properties.ContentLength ?? 0,
                        blob.Properties.CreatedOn?.ToUniversalTime(), blob.Properties.LastModified?.ToUniversalTime()));
                }
                return new CloudFlatListing(items, truncated);
            });
        }

        public async Task<CloudHierarchyPage> ListHierarchyPageAsync(string container, string prefix, string? continuationToken,
            int pageSize, CancellationToken ct = default)
        {
            return await RunAsync("Listing blobs by folder", isListing: true, async () =>
            {
                var containerClient = Service.GetBlobContainerClient(container);
                var pages = containerClient.GetBlobsByHierarchyAsync(new GetBlobsByHierarchyOptions { Delimiter = "/", Prefix = string.IsNullOrEmpty(prefix) ? null : prefix }, ct)
                    .AsPages(string.IsNullOrEmpty(continuationToken) ? null : continuationToken, pageSize);
                await foreach (Page<BlobHierarchyItem> page in pages)
                {
                    var items = page.Values.Select(item => item.IsPrefix
                        ? new CloudHierarchyItem(true, item.Prefix, 0, null, null)
                        : new CloudHierarchyItem(false, item.Blob.Name, item.Blob.Properties.ContentLength ?? 0,
                            item.Blob.Properties.CreatedOn?.ToUniversalTime(), item.Blob.Properties.LastModified?.ToUniversalTime()))
                        .ToList();
                    return new CloudHierarchyPage(items, string.IsNullOrEmpty(page.ContinuationToken) ? null : page.ContinuationToken);
                }
                return new CloudHierarchyPage(Array.Empty<CloudHierarchyItem>(), null);
            });
        }

        public async Task<CloudSasGrant> CreateSasUrisAsync(string container, IReadOnlyCollection<string> blobNames, CloudAccess access,
            CancellationToken ct = default)
        {
            return await RunAsync("Signing SAS URLs", isListing: false, async () =>
            {
                (BlobSasPermissions permissions, TimeSpan lifetime) = access switch
                {
                    CloudAccess.Read => (BlobSasPermissions.Read, _readSasLifetime),
                    CloudAccess.Write => (BlobSasPermissions.Create | BlobSasPermissions.Write, _writeSasLifetime),
                    CloudAccess.Create => (BlobSasPermissions.Create, ShortSasLifetime),
                    CloudAccess.Delete => (BlobSasPermissions.Delete, ShortSasLifetime),
                    _ => throw new ArgumentOutOfRangeException(nameof(access))
                };

                UserDelegationKey? key = _signsWithSharedKey ? null : await GetDelegationKeyAsync(ct);
                DateTimeOffset expiresOn = DateTimeOffset.UtcNow + lifetime;
                if (key != null && key.SignedExpiresOn < expiresOn)
                {
                    expiresOn = key.SignedExpiresOn;
                }

                var containerClient = Service.GetBlobContainerClient(container);
                var urls = new Dictionary<string, Uri>(StringComparer.Ordinal);
                foreach (string blobName in blobNames)
                {
                    // No StartsOn: a SAS without a start time is valid at once, whatever the client's clock says.
                    var builder = new BlobSasBuilder
                    {
                        BlobContainerName = container,
                        BlobName = blobName,
                        Resource = "b",
                        Protocol = _sasProtocol,
                        ExpiresOn = expiresOn
                    };
                    builder.SetPermissions(permissions);

                    BlobClient blobClient = containerClient.GetBlobClient(blobName);
                    urls[blobName] = key == null
                        ? blobClient.GenerateSasUri(builder)
                        : new BlobUriBuilder(blobClient.Uri) { Sas = builder.ToSasQueryParameters(key, Service.AccountName) }.ToUri();
                }
                return new CloudSasGrant(urls, expiresOn);
            });
        }

        private BlobServiceClient Service =>
            _service ?? throw new CloudStorageException("Cloud storage is not configured.", isBadRequest: false);

        /// <summary>The known container names, listed again when older than <see cref="ContainerSetMaxAge"/>. Call under <see cref="_containerLock"/>.</summary>
        private async Task<HashSet<string>> GetContainerSetAsync(CancellationToken ct)
        {
            if (_containers != null && DateTimeOffset.UtcNow - _containersFetchedAt < ContainerSetMaxAge)
            {
                return _containers;
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            await foreach (BlobContainerItem item in Service.GetBlobContainersAsync(cancellationToken: ct))
            {
                if (CloudPathRules.IsContainerOfArea(CloudArea.SaveTransfer, item.Name)
                    || CloudPathRules.IsContainerOfArea(CloudArea.Replay, item.Name))
                {
                    names.Add(item.Name);
                }
            }
            _containers = names;
            _containersFetchedAt = DateTimeOffset.UtcNow;
            return names;
        }

        /// <summary>
        /// The cached delegation key, requested again when less than <see cref="DelegationKeyRefreshMargin"/> remains. A
        /// failed refresh keeps the old key while it outlives the longest SAS.
        /// </summary>
        private async Task<UserDelegationKey> GetDelegationKeyAsync(CancellationToken ct)
        {
            UserDelegationKey? key = _delegationKey;
            if (key != null && key.SignedExpiresOn - DateTimeOffset.UtcNow > DelegationKeyRefreshMargin)
            {
                return key;
            }

            await _keyLock.WaitAsync(ct);
            try
            {
                key = _delegationKey;
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (key != null && key.SignedExpiresOn - now > DelegationKeyRefreshMargin)
                {
                    return key;
                }

                try
                {
                    UserDelegationKey fresh = (await Service.GetUserDelegationKeyAsync(null, now + DelegationKeyLifetime, ct)).Value;
                    _delegationKey = fresh;
                    return fresh;
                }
                catch (Exception ex) when (ex is not OperationCanceledException
                    && key != null && key.SignedExpiresOn - now > LongestSasLifetime)
                {
                    _logger.LogWarning("Refreshing the user delegation key failed ({ExceptionType}); the current key, valid until {ExpiresOn:u}, stays in use.",
                        ex.GetType().Name, key.SignedExpiresOn);
                    SentrySdk.CaptureException(ex);
                    return key;
                }
            }
            finally
            {
                _keyLock.Release();
            }
        }

        /// <summary>Runs one storage operation; every failure but a cancellation becomes a <see cref="CloudStorageException"/>.</summary>
        private static async Task<T> RunAsync<T>(string operation, bool isListing, Func<Task<T>> action)
        {
            try
            {
                return await action();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (CloudStorageException)
            {
                throw;
            }
            catch (RequestFailedException ex)
            {
                throw new CloudStorageException($"{operation} failed: Azure Storage answered {ex.Status} {ex.ErrorCode}.",
                    isBadRequest: isListing && ex.Status == 400, ex);
            }
            catch (Exception ex)
            {
                throw new CloudStorageException($"{operation} failed: {ex.GetType().Name}.", isBadRequest: false, ex);
            }
        }
    }
}
