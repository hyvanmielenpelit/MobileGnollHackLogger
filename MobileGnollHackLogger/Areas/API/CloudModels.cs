namespace MobileGnollHackLogger.Areas.API
{
    /*
     * The form models carry no validation attributes and only nullable properties: under [ApiController] a failed
     * attribute is answered before the action runs with a JSON ModelState body, and the token-only actions must accept
     * a form without credentials. CloudController makes every check itself and answers in plain text.
     */

    /// <summary>The form of <c>api/cloud/savetransfer/list</c> and <c>api/cloud/replay/list</c>.</summary>
    public class CloudListFormModel
    {
        public string? UserName { get; set; }
        public string? Password { get; set; }
        public string? AntiForgeryToken { get; set; }
        public string? VersionCompat { get; set; }
        public string? Prefix { get; set; }
        public string? ContinuationToken { get; set; }
    }

    /// <summary>The form of <c>api/cloud/savetransfer/access</c> and <c>api/cloud/replay/access</c>.</summary>
    public class CloudAccessFormModel
    {
        public string? UserName { get; set; }
        public string? Password { get; set; }
        public string? AntiForgeryToken { get; set; }
        public string? VersionCompat { get; set; }
        public string? Access { get; set; }
        public List<string>? Paths { get; set; }
    }

    /// <summary>A blob of a save transfer listing; <see cref="Name"/> is relative to the player's folder.</summary>
    public sealed record SaveTransferListItem(string Name, long Length, DateTimeOffset? CreatedOn, DateTimeOffset? LastModified);

    public sealed record SaveTransferListResponse(IReadOnlyList<SaveTransferListItem> Items, bool Truncated);

    /// <summary>A folder (with its trailing <c>/</c>) or a blob of a replay listing, by full name.</summary>
    public sealed record ReplayListItem(bool IsPrefix, string Name, long Length, DateTimeOffset? CreatedOn, DateTimeOffset? LastModified);

    public sealed record ReplayListResponse(IReadOnlyList<ReplayListItem> Items, string? ContinuationToken);

    /// <summary>SAS URLs keyed by the paths exactly as the client sent them, and the earliest expiry among them.</summary>
    public sealed record CloudAccessResponse(IReadOnlyDictionary<string, string> Urls, DateTimeOffset ExpiresOn);
}
