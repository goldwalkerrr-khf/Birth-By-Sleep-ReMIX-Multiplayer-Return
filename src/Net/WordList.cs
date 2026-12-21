namespace MirageNet.Net
{
    /// <summary>
    /// The words <see cref="WordFilter"/> looks for, kept apart because the list is explicit. Plain data: lower case,
    /// letters only, matched after leetspeak is undone. Adapted from insaniquarium-remastered (MIT).
    /// </summary>
    internal static class WordList
    {
        /// <summary>Bad anywhere inside a word ("fuckface", "bullshit").</summary>
        internal static readonly string[] Anywhere =
        {
            "fuck", "shit", "nigg", "faggot", "bitch", "whore", "slut", "retard", "pussy", "asshole", "bastard", "motherf",
            "dickhead", "cocksuck", "wanker", "twat", "jizz", "dildo", "porn", "hentai", "hitler", "killyourself", "molest",
        };

        /// <summary>Bad only as a whole word: inside longer words they are innocent ("class", "Scunthorpe", "therapist").</summary>
        internal static readonly string[] Whole =
        {
            "ass", "arse", "fag", "fags", "cock", "dick", "dicks", "tit", "tits", "cum", "sex", "rape", "raped", "rapist", "nude",
            "nudes", "hoe", "hoes", "piss", "wank", "boob", "boobs", "penis", "vagina", "anal", "homo", "coon", "cunt", "cunts",
            "fuk", "fck", "kys", "kkk", "nazi", "nazis", "pedo", "pedos", "spic", "chink", "kike", "tranny",
        };

        /// <summary>Top-level domains that make "word.tld" a link.</summary>
        internal static readonly string[] Tlds =
        {
            "com", "net", "org", "io", "gg", "xyz", "ru", "de", "uk", "co", "tv", "me", "ly", "app", "dev", "link", "site", "info",
            "biz", "us", "eu", "fr", "cn", "jp", "to", "cc", "be", "nl", "pl", "in", "top", "club", "online", "shop", "live",
        };
    }
}
