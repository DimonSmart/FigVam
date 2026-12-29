using FigVam.Application.Documents;
using FigVam.Domain.Documents;
using FigVam.Infrastructure.Documents;

namespace FigVam.Server.Documents;

public static class DocumentServices
{
    public static void AddDocumentServices(this WebApplicationBuilder builder)
    {
        var directory = builder.Configuration["Storage:Directory"];
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("Storage:Directory is required.");
        var quotaBytes = builder.Configuration.GetValue("Storage:UserQuotaBytes", 1024L * 1024 * 1024);
        if (quotaBytes is <= 0 or > 9_007_199_254_740_991L)
            throw new InvalidOperationException("Storage:UserQuotaBytes must be a positive safe integer.");
        builder.Services.AddSingleton(new UserStorageQuota(quotaBytes));
        var fullPath = Path.GetFullPath(directory, builder.Environment.ContentRootPath);
        var catalogPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "lucide-icon-names.json");
        var names = System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(catalogPath));
        if (names is not { Length: > 0 } || !names.Contains("circle", StringComparer.Ordinal))
            throw new InvalidOperationException("The generated Lucide catalog is missing or invalid.");
        var profile = new VisualNodeProfile(names);
        var journal = new SqliteDocumentJournal(fullPath, profile, quotaBytes);
        builder.Services.AddSingleton<INodeProfile>(profile);
        builder.Services.AddSingleton(journal);
        builder.Services.AddSingleton<IDocumentAssetStore>(journal);
        builder.Services.AddSingleton<IDocumentAssets, DocumentAssets>();
        builder.Services.AddSingleton<IDocumentAssetUploadResultReader>(journal);
        builder.Services.AddSingleton(new AssetImportLocks(fullPath));
        builder.Services.AddSingleton<ExternalImageDownloader>();
        builder.Services.AddSingleton<DocumentImageImport>();
        builder.Services.AddSingleton<IDocumentAccessService>(journal);
        builder.Services.AddSingleton<IDocumentListQuery>(journal);
        builder.Services.AddSingleton<IDocumentStorage>(journal);
        builder.Services.AddHostedService<DocumentStorageMaintenanceService>();
        builder.Services.AddSingleton<IDocumentAuthorization>(journal);
        builder.Services.AddSingleton<IDocumentCommandJournal>(journal);
        builder.Services.AddSingleton<IDocumentBatchJournal>(journal);
        builder.Services.AddSingleton<DocumentBatchExecutor>();
        builder.Services.AddSingleton<IDocumentCommandResultReader>(journal);
        builder.Services.AddSingleton<IDocumentStateReader>(journal);
        builder.Services.AddSingleton<IDocumentEventJournal>(journal);
        builder.Services.AddSingleton<IDocumentReconnectReader, DocumentReconnectReader>();
        builder.Services.AddSingleton<IDocumentSubscriptions, DocumentSubscriptions>();
        builder.Services.AddSingleton<DocumentSubscriptionLimits>();
        builder.Services.AddSingleton<IDocumentVersionStore>(journal);
        builder.Services.AddSingleton<IDocumentVersionReader, DocumentVersionReader>();
        builder.Services.AddSingleton<IDocumentPresence>(services => new DocumentPresence(
            services.GetRequiredService<IDocumentAuthorization>(), TimeProvider.System, TimeSpan.FromMinutes(1)));
        builder.Services.AddSingleton<DocumentSearchQuery>();
        builder.Services.AddSingleton<DocumentStructureQueries>();
        builder.Services.AddSingleton<IDocumentStructureQueries>(services => services.GetRequiredService<DocumentStructureQueries>());
        builder.Services.AddSingleton<DocumentStyleQueries>();
        builder.Services.AddSingleton<IDocumentRevisionDiff, DocumentRevisionDiff>();
        builder.Services.AddSingleton<DocumentDiagnostics>();
        builder.Services.AddSingleton<IDocumentDiagnostics>(services => services.GetRequiredService<DocumentDiagnostics>());
        builder.Services.AddSingleton<DesignInspectionService>();
        builder.Services.AddSingleton<IDesignInspectionRender, FigVam.Server.Mcp.DesignInspectionRender>();
        builder.Services.AddSingleton<IDocumentScenarioQueries, DocumentScenarioQueries>();
        builder.Services.AddSingleton<IScenarioCapabilitiesQuery, ScenarioCapabilitiesQuery>();
        builder.Services.AddSingleton<IDocumentPreviewFactory, DocumentPreviewFactory>();
        builder.Services.AddSingleton<PreviewSessionStore>();
        builder.Services.AddSingleton<IDocumentScreenVariantQueries, DocumentScreenVariantQueries>();
        builder.Services.AddSingleton<IDocumentScreenVariantDiff, DocumentScreenVariantDiff>();
        builder.Services.AddSingleton<IDocumentRepeaterQueries, DocumentRepeaterQueries>();
        builder.Services.AddSingleton<IDocumentDatasetQueries, DocumentDatasetQueries>();
        builder.Services.AddSingleton<IDocumentTokenQueries, DocumentTokenQueries>();
        builder.Services.AddSingleton<IDocumentTokenExporter, DocumentTokenExporter>();
        builder.Services.AddSingleton<IDocumentResourceExporter, DocumentResourceExporter>();
        builder.Services.AddSingleton<IDocumentJsonExporter, DocumentJsonExporter>();
        builder.Services.AddSingleton<IDocumentContainerExporter, DocumentContainerExporter>();
        builder.Services.AddSingleton<IDocumentFileReader, DocumentFileReader>();
        builder.Services.AddSingleton<ComponentPackageExporter>();
        builder.Services.AddSingleton<ComponentPackageImporter>();
        builder.Services.AddSingleton<ISharedLibraryStore>(journal);
        builder.Services.AddSingleton<SharedLibraries>();
        builder.Services.AddSingleton<IDocumentImportStore>(journal);
        builder.Services.AddSingleton<IDocumentFileImporter, DocumentFileImporter>();
        builder.Services.AddSingleton<IDocumentComponentQueries, DocumentComponentQueries>();
        builder.Services.AddSingleton<IDocumentCommandHandler, DocumentCommandHandler>();
    }
}
