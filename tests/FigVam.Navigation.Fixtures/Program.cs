using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;

const string usage = """
    Usage: FigVam.Navigation.Fixtures <new-output-directory> <small|medium|large|all> [depth]
           FigVam.Navigation.Fixtures <new-output-directory> synchronization
           FigVam.Navigation.Fixtures <new-output-directory> synchronization-preview-large
           FigVam.Navigation.Fixtures <new-output-directory> custom <pages> <screens-per-page> <nodes-per-screen> <depth>
    Custom fixtures support 1–100 pages, 1–10 screens per page, up to 200 screens in total,
    up to 1,000 source nodes per screen and a tree depth of 4–32. Minimum nodes per screen is depth + 34.
    """;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["mutations", var mutationOutput, var samples])
    return await DocumentMutationBenchmark.RunAsync(mutationOutput, int.Parse(samples, CultureInfo.InvariantCulture));
if (args is ["--help"] or []) { Console.WriteLine(usage); return 0; }
try
{
    var shapes = FixtureShape.Parse(args);
    var output = Path.GetFullPath(args[0]);
    if (Path.Exists(output))
        throw new ArgumentException("Output must be a new directory.");
    var staging = output + ".building-" + Guid.NewGuid().ToString("N");
    Directory.CreateDirectory(staging);
    foreach (var shape in shapes)
    {
        Console.WriteLine($"Generating {shape.Name} ({shape.Pages} × {shape.ScreensPerPage} screens, {shape.NodesPerScreen} nodes each)");
        var fixture = new FixtureBuilder(shape);
        var initial = fixture.Build();
        var directory = Path.Combine(staging, shape.Name);
        var storage = Path.Combine(directory, "storage");
        var profile = new VisualNodeProfile();
        var journal = new SqliteDocumentJournal(storage, profile);
        var owner = new DocumentActor("local-developer");
        DocumentAccessResult access;
        try { access = await journal.CreateImportedAsync(initial, fixture.Assets, owner); }
        catch (InvalidDataException error)
        {
            var diagnostics = DocumentStructureValidator.Validate(initial, profile)
                .Select(issue => $"{issue.Code} {issue.ObjectId} {issue.Property}: {issue.Message}");
            throw new InvalidDataException($"Fixture seed is invalid:\n{string.Join("\n", diagnostics.Distinct().Take(15))}", error);
        }
        if (access.Code != "ACCEPTED" || !await journal.CanReadAsync(owner, initial.Id, default))
            throw new InvalidOperationException($"Failed to register {shape.Name}: {access.Code}");

        var titleId = fixture.Id("screen/0/title");
        var commands = new[] { "Inventory overview", initial.Screens[0].Name! };
        for (var index = 0; index < commands.Length; index++)
        {
            var commandId = fixture.Id($"edit/{index}");
            var timestamp = DateTimeOffset.UnixEpoch.AddSeconds(index);
            var value = new NodeStringValue(commands[index]);
            // Use the journal's normal transaction/replay path with a fixed clock for repeatable history.
            var result = await journal.ExecuteAsync(initial.Id, commandId, (state, _, _) =>
            {
                var previous = state ?? throw new InvalidOperationException("Missing fixture snapshot");
                var document = DocumentStructureEditor.SetNodeProperty(previous.Document, titleId, "text", value);
                var next = new DocumentState(document, previous.Revision + 1);
                return new DocumentChange(new(initial.Id, commandId, "ACCEPTED", next.Revision, owner.Id, null,
                    timestamp, NodeId: titleId, Property: "text"), next, new NodePropertySet(titleId, "text", value));
            });
            if (!result.Accepted) throw new InvalidOperationException($"Fixture edit failed: {result.Code}");
        }

        var reopened = new SqliteDocumentJournal(storage, profile);
        var state = await reopened.ReadAsync(initial.Id) ?? throw new InvalidOperationException("Fixture did not reopen.");
        var revisionOne = (await reopened.ReadAsync(initial.Id, 1)).State;
        if (revisionOne?.Document.Nodes.Single(node => node.Id == titleId).Properties["text"] != new NodeStringValue(commands[0]))
            throw new InvalidOperationException("Fixture historical revision did not replay.");
        var history = (await reopened.ReadHistoryAsync(initial.Id, owner.Id)).Entries
            ?? throw new InvalidOperationException("Fixture history unavailable.");
        if (state.Revision != commands.Length || history.Count != commands.Length ||
            !history.OrderBy(entry => entry.Result.Revision).Select(entry => entry.Result.CommandId)
                .SequenceEqual(commands.Select((_, index) => fixture.Id($"edit/{index}"))))
            throw new InvalidOperationException("Unexpected fixture revision or history.");

        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        string Digest<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
        var structure = FixtureVerification.Check(shape, state.Document, profile, fixture);
        var manifest = new
        {
            shape, documentId = state.Document.Id, state.Revision,
            storageFile = $"storage/{state.Document.Id:N}.sqlite",
            owner = owner.Id,
            stateSha256 = Digest(state.Document),
            historySha256 = Digest(history),
            commands = history.OrderBy(entry => entry.Result.Revision).Select(entry => new
            {
                entry.Result.CommandId, entry.Result.Revision, entry.Result.Timestamp, entry.Type, entry.Status
            }),
            structure
        };
        await File.WriteAllTextAsync(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(manifest, options) + "\n");
        Console.WriteLine($"{shape.Name}: {structure.SourceNodes:N0} source nodes, {shape.Pages * shape.ScreensPerPage} screens, revision {state.Revision}");
    }
    Directory.Move(staging, output);
    Console.WriteLine(output);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine(usage);
    return 1;
}

internal sealed record FixtureShape(string Name, int Pages, int ScreensPerPage, int NodesPerScreen, int Depth)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Synchronization { get; init; }

    public static FixtureShape[] Parse(string[] args)
    {
        static int Number(string value) => int.Parse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture);

        var presets = new[]
        {
            new FixtureShape("small", 5, 2, 100, 5),
            new FixtureShape("medium", 20, 2, 250, 5),
            new FixtureShape("large", 50, 2, 500, 5)
        };
        FixtureShape[] selected = args switch
        {
            [_, "custom", var pages, var screens, var nodes, var depth] =>
                [new("custom", Number(pages), Number(screens), Number(nodes), Number(depth))],
            [_, "all"] => presets,
            [_, "synchronization"] =>
            [
                new("small", 5, 2, 100, 5) { Synchronization = true },
                new("medium", 15, 2, 200, 5) { Synchronization = true },
                new("large", 30, 2, 350, 5) { Synchronization = true }
            ],
            [_, "synchronization-preview-large"] =>
                [new("preview-large", 30, 2, 250, 5) { Synchronization = true }],
            [_, "all", var depth] => presets.Select(shape => shape with { Depth = Number(depth) }).ToArray(),
            [_, var name] => [presets.Single(shape => shape.Name == name)],
            [_, var name, var depth] => [presets.Single(shape => shape.Name == name) with { Depth = Number(depth) }],
            _ => throw new ArgumentException("Invalid fixture arguments.")
        };
        if (selected.Any(shape => shape.Pages is < 1 or > 100 || shape.ScreensPerPage is < 1 or > 10 ||
            shape.Pages * shape.ScreensPerPage > 200 || shape.Depth is < 4 or > 32 ||
            shape.NodesPerScreen > 1000 || shape.NodesPerScreen < shape.Depth + 34))
            throw new ArgumentException("Fixture size or depth is outside the supported range.");
        return selected;
    }
}
