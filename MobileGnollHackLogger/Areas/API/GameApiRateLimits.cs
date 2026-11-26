namespace MobileGnollHackLogger.Areas.API
{
    /// <summary>Names of the website's rate-limiting policies, registered in Program.cs.</summary>
    public static class GameApiRateLimits
    {
        /// <summary>Per remote IP on the game APIs' POST actions; far above one client's worst retry loop.</summary>
        public const string GameApiFlood = "GameApiFlood";

        /// <summary>Per remote IP on the Razor account pages that sign in or send email.</summary>
        public const string AccountPages = "AccountPages";

        /// <summary>Per remote IP on the replay listing and grants, which need no account to read.</summary>
        public const string CloudAnonymous = "CloudAnonymous";

        /// <summary>Per remote IP on the Discord relay; its cap across all callers is in DiscordRelayService.</summary>
        public const string ForumPost = "ForumPost";
    }
}
