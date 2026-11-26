using System.Globalization;
using System.Text.RegularExpressions;

namespace MobileGnollHackLogger.Areas.API
{
    /// <summary>The two blob areas the game clients use.</summary>
    public enum CloudArea
    {
        SaveTransfer,
        Replay
    }

    /// <summary>
    /// Validation of what a game client sends to the cloud endpoints, and the container and blob names built from it.
    /// The path rules are the boundary between players' folders: every name a write uses is built here, on the server,
    /// from a validated relative path and the authenticated account's user name.
    /// </summary>
    public static class CloudPathRules
    {
        public const int MaxPathLength = 512;
        public const int MaxSegments = 3;
        public const int MaxPathsPerRequest = 32;
        public const int MaxPasswordLength = 63;
        public const int MaxContinuationTokenLength = 2048;

        private static readonly Regex UserNamePattern = new(@"^[A-Za-z0-9][A-Za-z0-9_]{0,30}$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>
        /// Parses a packed version number written in plain decimal digits: no sign, no spaces, no hexadecimal, and
        /// within the range of an unsigned 32-bit integer.
        /// </summary>
        public static bool TryParseVersionCompat(string? text, out uint versionCompat)
        {
            versionCompat = 0;
            if (string.IsNullOrEmpty(text) || !text.All(char.IsAsciiDigit))
            {
                return false;
            }
            return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out versionCompat);
        }

        /// <summary><c>savetransfers</c> or <c>replays</c> for version 0, otherwise with <c>-&lt;versionCompat&gt;</c> appended.</summary>
        public static string ContainerName(CloudArea area, uint versionCompat)
        {
            string baseName = ContainerBaseName(area);
            return versionCompat == 0 ? baseName : baseName + "-" + versionCompat.ToString(CultureInfo.InvariantCulture);
        }

        public static string ContainerBaseName(CloudArea area) => area switch
        {
            CloudArea.SaveTransfer => "savetransfers",
            CloudArea.Replay => "replays",
            _ => throw new ArgumentOutOfRangeException(nameof(area))
        };

        /// <summary>Whether <paramref name="containerName"/> is a container of <paramref name="area"/>.</summary>
        public static bool IsContainerOfArea(CloudArea area, string containerName)
        {
            string baseName = ContainerBaseName(area);
            return string.Equals(containerName, baseName, StringComparison.Ordinal)
                || containerName.StartsWith(baseName + "-", StringComparison.Ordinal);
        }

        /// <summary>The pattern of <see cref="LoginInfoModel.UserName"/>.</summary>
        public static bool IsValidUserName(string? userName) => userName != null && UserNamePattern.IsMatch(userName);

        public static bool IsValidPassword(string? password) =>
            !string.IsNullOrEmpty(password) && password.Length <= MaxPasswordLength;

        /// <summary>
        /// A path naming one blob: not empty, not ending with <c>/</c>, at most <paramref name="maxSegments"/> segments,
        /// and none of the structural rejections of <see cref="HasStructuralDefect"/>.
        /// </summary>
        public static bool IsValidPath(string? path, int maxSegments = MaxSegments)
        {
            if (string.IsNullOrEmpty(path) || path.EndsWith('/'))
            {
                return false;
            }
            return !HasStructuralDefect(path, path, maxSegments);
        }

        /// <summary>
        /// A listing prefix: empty, or ending with <c>/</c> and passing the same rules as a path once that last
        /// <c>/</c> is removed.
        /// </summary>
        public static bool IsValidPrefix(string? prefix, int maxSegments = MaxSegments)
        {
            if (string.IsNullOrEmpty(prefix))
            {
                return true;
            }
            if (!prefix.EndsWith('/'))
            {
                return false;
            }
            return !HasStructuralDefect(prefix, prefix[..^1], maxSegments);
        }

        /// <summary><c>&lt;userName&gt;/&lt;relativePath&gt;</c>; both parts must already be validated.</summary>
        public static string UserBlobName(string userName, string relativePath) => userName + "/" + relativePath;

        /// <summary>
        /// Rejects text longer than <see cref="MaxPathLength"/>, a leading <c>/</c>, <c>//</c>, <c>\</c>, a control
        /// character, and an empty, <c>.</c> or <c>..</c> segment of <paramref name="segmentsText"/>, or more segments than
        /// <paramref name="maxSegments"/>.
        /// </summary>
        private static bool HasStructuralDefect(string fullText, string segmentsText, int maxSegments)
        {
            if (fullText.Length > MaxPathLength || fullText.StartsWith('/')
                || fullText.Contains("//", StringComparison.Ordinal) || fullText.Contains('\\'))
            {
                return true;
            }
            foreach (char c in fullText)
            {
                if (c < ' ' || c == '\u007F')
                {
                    return true;
                }
            }

            string[] segments = segmentsText.Split('/');
            if (segments.Length > maxSegments)
            {
                return true;
            }
            foreach (string segment in segments)
            {
                if (segment.Length == 0 || segment == "." || segment == "..")
                {
                    return true;
                }
            }
            return false;
        }
    }
}
