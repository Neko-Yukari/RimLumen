using Steamworks;
using Steamworks.Data;
using Steamworks.Ugc;

// Updates an existing Workshop item through the Steamworks UGC API (ISteamUGC), signed in as the running Steam client's
// user. Only content, preview image and change note are written; title, description, visibility and tags stay untouched.
// Usage: WorkshopUpload --app 294100 --item <id> --content <dir> --preview <png> --changenote-file <txt> [--dry-run true]
// --dry-run signs in, checks the item exists and belongs to this user, and stops before writing anything.
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Dictionary<string, string> opts = ParseArgs(args);
        uint appId = uint.Parse(Required(opts, "app"));
        ulong itemId = ulong.Parse(Required(opts, "item"));
        string content = Path.GetFullPath(Required(opts, "content"));
        string preview = Path.GetFullPath(Required(opts, "preview"));
        string changeNote = File.ReadAllText(Required(opts, "changenote-file")).Trim();
        if (!Directory.Exists(content)) throw new DirectoryNotFoundException($"content folder not found: {content}");
        if (!File.Exists(preview)) throw new FileNotFoundException($"preview image not found: {preview}");
        if (changeNote.Length == 0) throw new InvalidDataException("change note is empty");

        SteamClient.Init(appId, asyncCallbacks: true);
        try
        {
            Console.WriteLine($"Steam user: {SteamClient.Name} ({SteamClient.SteamId}); item {itemId}; content {content}");
            // Querying the user's own published items also proves ownership and covers hidden items.
            using ResultPage page = await Query.Items.WhereUserPublished(SteamClient.SteamId)
                    .WithFileId(new PublishedFileId { Value = itemId }).GetPageAsync(1)
                ?? throw new InvalidOperationException("Workshop query failed; check the Steam client connection");
            Item item = page.Entries.FirstOrDefault(e => e.Id.Value == itemId);
            if (item.Id.Value != itemId)
                throw new InvalidOperationException($"Workshop item {itemId} is not among the items published by {SteamClient.SteamId}");
            Console.WriteLine($"item title='{item.Title}' updated={item.Updated:u}");
            if (opts.TryGetValue("dry-run", out string? dry) && bool.Parse(dry)) return 0;
            var progress = new Progress<float>(p => Console.WriteLine($"progress {p:P0}"));
            PublishResult result = await new Editor(new PublishedFileId { Value = itemId })
                .WithContent(content)
                .WithPreviewFile(preview)
                .WithChangeLog(changeNote)
                .SubmitAsync(progress);
            Console.WriteLine($"result={result.Result} success={result.Success} needsAgreement={result.NeedsWorkshopAgreement} file={result.FileId.Value}");
            return result.Success ? 0 : 1;
        }
        finally
        {
            SteamClient.Shutdown();
        }
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var opts = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                throw new ArgumentException($"expected --name value pairs, got '{args[i]}'");
            opts[args[i][2..]] = args[i + 1];
        }
        return opts;
    }

    private static string Required(Dictionary<string, string> opts, string name) =>
        opts.TryGetValue(name, out string? value) ? value : throw new ArgumentException($"missing --{name}");
}
