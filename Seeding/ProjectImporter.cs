using System.Text.Json;
using System.Text.Json.Nodes;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.IO;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.PropertyEditors;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Strings;
using Umbraco.Extensions;
using File = System.IO.File;

namespace BroudoHoldings.Seeding;

/// <summary>
/// Development, or when Broudo:ImportProjects is on. Loads the projects that tools/prepare_project_import.py prepared
/// from the shared Excel (Seeding/Projects/projects.json and its images) into Umbraco: creates or updates a project
/// page per row (matched by name) and uploads its images to Media/Projects/&lt;name&gt;. A project is changed only when
/// its row or images changed since the last import, so edits in the backoffice stay until the Excel changes.
/// Also moves the prototype's sample projects ("[Project name …]") to the recycle bin, at every start.
/// </summary>
public class ProjectImporter : INotificationAsyncHandler<UmbracoApplicationStartedNotification>
{
    private const string Folder = "Seeding/Projects";
    private const string HashKey = "Broudo.ProjectImport.";

    private readonly IHostEnvironment _environment;
    private readonly IConfiguration _configuration;
    private readonly IContentService _contentService;
    private readonly IMediaService _mediaService;
    private readonly ITemplateService _templateService;
    private readonly ILanguageService _languageService;
    private readonly IKeyValueService _keyValueService;
    private readonly MediaFileManager _mediaFileManager;
    private readonly MediaUrlGeneratorCollection _mediaUrlGenerators;
    private readonly IShortStringHelper _shortStringHelper;
    private readonly IContentTypeBaseServiceProvider _contentTypeBaseServiceProvider;
    private readonly ILogger<ProjectImporter> _logger;
    private string _culture = "en-US";

    public ProjectImporter(
        IHostEnvironment environment,
        IConfiguration configuration,
        IContentService contentService,
        IMediaService mediaService,
        ITemplateService templateService,
        ILanguageService languageService,
        IKeyValueService keyValueService,
        MediaFileManager mediaFileManager,
        MediaUrlGeneratorCollection mediaUrlGenerators,
        IShortStringHelper shortStringHelper,
        IContentTypeBaseServiceProvider contentTypeBaseServiceProvider,
        ILogger<ProjectImporter> logger)
    {
        _environment = environment;
        _configuration = configuration;
        _contentService = contentService;
        _mediaService = mediaService;
        _templateService = templateService;
        _languageService = languageService;
        _keyValueService = keyValueService;
        _mediaFileManager = mediaFileManager;
        _mediaUrlGenerators = mediaUrlGenerators;
        _shortStringHelper = shortStringHelper;
        _contentTypeBaseServiceProvider = contentTypeBaseServiceProvider;
        _logger = logger;
    }

    public async Task HandleAsync(UmbracoApplicationStartedNotification notification, CancellationToken cancellationToken)
    {
        if (!_environment.IsDevelopment() && !_configuration.GetValue<bool>("Broudo:ImportProjects"))
        {
            return;
        }

        var path = Path.Combine(_environment.ContentRootPath, Folder, "projects.json");
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            await ImportAsync(JsonNode.Parse(await File.ReadAllTextAsync(path, cancellationToken))!["projects"]!.AsArray());
        }
        catch (Exception exception)
        {
            // Never stop the site from starting because of the import
            _logger.LogError(exception, "Project import failed.");
        }
    }

    private async Task ImportAsync(JsonArray projects)
    {
        var home = _contentService.GetRootContent().FirstOrDefault(item => item.ContentType.Alias == "HomePage");
        var projectsPage = home is null ? null : Children(home.Id).FirstOrDefault(item => item.ContentType.Alias == "ProjectsPage");
        var marketsPage = home is null ? null : Children(home.Id).FirstOrDefault(item => item.ContentType.Alias == "MarketsPage");
        if (projectsPage is null)
        {
            _logger.LogWarning("Project import skipped: the Projects page does not exist yet.");
            return;
        }

        _culture = await _languageService.GetDefaultIsoCodeAsync();
        var markets = marketsPage is null ? [] : Children(marketsPage.Id).ToList();
        var templateId = (await _templateService.GetAsync("ProjectPage"))?.Id;

        RemoveSamples(projectsPage);

        foreach (var project in projects.Select(item => item!.AsObject()))
        {
            var name = (string)project["name"]!;
            var hash = (string)project["hash"]!;
            var existing = Children(projectsPage.Id).FirstOrDefault(item =>
                item.ContentType.Alias == "ProjectPage" && string.Equals(item.GetCultureName(_culture) ?? item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && _keyValueService.GetValue(HashKey + project["slug"]) == hash)
            {
                continue;
            }

            var content = existing ?? _contentService.Create(name, projectsPage.Id, "ProjectPage");
            content.SetCultureName(name, _culture);
            content.TemplateId ??= templateId;
            SetValues(content, project, markets);

            var save = _contentService.Save(content);
            if (!save.Success)
            {
                _logger.LogError("Project import: could not save {Name}: {Status}.", name, save.Result);
                continue;
            }

            var publish = _contentService.Publish(content, [_culture]);
            if (!publish.Success)
            {
                _logger.LogError("Project import: could not publish {Name}: {Status}.", name, publish.Result);
                continue;
            }

            _keyValueService.SetValue(HashKey + project["slug"], hash);
            _logger.LogInformation("Project import: {Action} {Name}.", existing is null ? "created" : "updated", name);
        }
    }

    private void SetValues(IContent content, JsonObject project, List<IContent> markets)
    {
        string? Text(string key) => project[key] is { } value ? (string)value! : null;
        void Set(string alias, object? value) => content.SetValue(alias, value, _culture);

        Set("projectType", JsonSerializer.Serialize(new[] { Text("projectType") }));
        Set("projectStatus", JsonSerializer.Serialize(new[] { Text("projectStatus") }));
        var marketName = Text("market");
        var market = markets.FirstOrDefault(item => string.Equals(item.GetCultureName(_culture) ?? item.Name, marketName, StringComparison.OrdinalIgnoreCase));
        if (market is null)
        {
            _logger.LogWarning("Project import: market '{Market}' not found for {Name}.", marketName, content.Name);
        }

        Set("market", market is null ? null : Udi.Create(Constants.UdiEntityType.Document, market.Key).ToString());
        foreach (var alias in new[] { "locationLabel", "neighborhood", "summary", "heroImageAltText", "style", "resultValue", "resultNote" })
        {
            Set(alias, Text(alias));
        }

        Set("body", project["body"] is { } body ? new JsonObject { ["markup"] = (string)body!, ["blocks"] = null }.ToJsonString() : null);
        foreach (var alias in new[] { "livingArea", "bedrooms", "year" })
        {
            Set(alias, project[alias] is { } value ? (int)value : null);
        }

        foreach (var alias in new[] { "bathrooms", "lotSize" })
        {
            Set(alias, project[alias] is { } value ? (decimal)value : null);
        }

        Set("showResults", project["showResults"] is { } show && (bool)show ? 1 : 0);

        // Images: a fresh folder per import, so changed or removed photos don't stay behind
        var folder = ProjectMediaFolder((string)content.GetCultureName(_culture)!);
        Set("heroImage", Picker(Upload(folder, Text("heroImage"))));
        Set("beforeImage", Picker(Upload(folder, Text("beforeImage"))));
        Set("afterImage", Picker(Upload(folder, Text("afterImage"))));
        Set("gallery", Picker(project["gallery"]?.AsArray().Select(item => Upload(folder, (string)item!)).ToArray() ?? []));
    }

    // ── Media ─────────────────────────────────────────────────────────────────

    private IMedia ProjectMediaFolder(string projectName)
    {
        var root = FolderUnder(Constants.System.Root, "Projects");
        var folder = _mediaService.GetPagedChildren(root.Id, 0, 1000, out _).FirstOrDefault(item => item.Name == projectName);
        if (folder is not null)
        {
            foreach (var old in _mediaService.GetPagedChildren(folder.Id, 0, 10000, out _).ToList())
            {
                _mediaService.Delete(old);
            }

            return folder;
        }

        return FolderUnder(root.Id, projectName);
    }

    private IMedia FolderUnder(int parentId, string name)
    {
        var children = parentId == Constants.System.Root ? _mediaService.GetRootMedia() : _mediaService.GetPagedChildren(parentId, 0, 1000, out _);
        if (children.FirstOrDefault(item => item.Name == name && item.ContentType.Alias == Constants.Conventions.MediaTypes.Folder) is { } found)
        {
            return found;
        }

        var folder = _mediaService.CreateMedia(name, parentId, Constants.Conventions.MediaTypes.Folder);
        _mediaService.Save(folder);
        return folder;
    }

    private IMedia? Upload(IMedia folder, string? relativePath)
    {
        if (relativePath is null)
        {
            return null;
        }

        var file = Path.Combine(_environment.ContentRootPath, Folder, relativePath);
        if (!File.Exists(file))
        {
            _logger.LogWarning("Project import: image {File} not found.", file);
            return null;
        }

        var fileName = Path.GetFileName(file);
        var media = _mediaService.CreateMedia(Path.GetFileNameWithoutExtension(fileName), folder, Constants.Conventions.MediaTypes.Image);
        using (var stream = File.OpenRead(file))
        {
            media.SetValue(_mediaFileManager, _mediaUrlGenerators, _shortStringHelper, _contentTypeBaseServiceProvider,
                Constants.Conventions.Media.File, fileName, stream);
        }

        _mediaService.Save(media);
        return media;
    }

    private static string? Picker(params IMedia?[] media)
    {
        var items = media.OfType<IMedia>().Select(item => new JsonObject
        {
            ["key"] = Guid.NewGuid(),
            ["mediaKey"] = item.Key,
            ["mediaTypeAlias"] = item.ContentType.Alias,
            ["crops"] = new JsonArray(),
            ["focalPoint"] = null,
        }).ToArray<JsonNode?>();
        return items.Length == 0 ? null : new JsonArray(items).ToJsonString();
    }

    // ── Sample projects ───────────────────────────────────────────────────────

    private void RemoveSamples(IContent projectsPage)
    {
        foreach (var sample in Children(projectsPage.Id).Where(item => item.Name?.StartsWith("[Project name") == true).ToList())
        {
            var result = _contentService.MoveToRecycleBin(sample);
            if (result.Success)
            {
                _logger.LogInformation("Project import: moved the sample project {Name} to the recycle bin.", sample.Name);
            }
            else
            {
                _logger.LogWarning("Project import: could not move the sample project {Name} to the recycle bin ({Result}).", sample.Name, result.Result);
            }
        }
    }

    private IEnumerable<IContent> Children(int parentId)
        => _contentService.GetPagedChildren(parentId, 0, 500, out _);
}
