namespace Reloaded.AutoIndexBuilder.Commands;

// Admin commands: hidden from DMs, where Discord does not apply DefaultMemberPermissions, and refused if run from one anyway.
[EnabledInDm(false)]
[RequireContext(ContextType.Guild)]
public class AddSourceCommand : InteractionModuleBase<SocketInteractionContext>
{
    private readonly Logger _logger;
    private readonly Settings _settings;
    private readonly IndexBuilderService _indexBuilder;

    public AddSourceCommand(Logger logger, Settings settings, IndexBuilderService indexBuilder)
    {
        _logger = logger;
        _settings = settings;
        _indexBuilder = indexBuilder;
    }

    [DefaultMemberPermissions(GuildPermission.Administrator)]
    [SlashCommand("addnuget", "Adds a NuGet source to the bot.", false, RunMode.Default)]
    public async Task AddNuGet(string? nugetUrl, string friendlyName, int? durationMinutes = 45)
    {
        // Validate
        if (string.IsNullOrEmpty(nugetUrl))
        {
            await RespondAsync(embed: Extensions.MakeErrorEmbed("You must specify a NuGet URL"));
            return;
        }
        
        // The test search can take longer than the 3 seconds Discord allows before the first response.
        await DeferAsync();
        try
        {
            var provider = new NuGetPackageProvider(NugetRepository.FromSourceUrl(nugetUrl));
            var results = await provider.SearchAsync("", 0, 10);
            await AddSourceCommon(new SourceEntry(nugetUrl), friendlyName, durationMinutes ?? 45);
        }
        catch (Exception e)
        {
            await HandleSourceError(e);
        }
    }
    
    [DefaultMemberPermissions(GuildPermission.Administrator)]
    [SlashCommand("addgamebanana", "Adds a NuGet source to the bot.", false, RunMode.Default)]
    public async Task AddGameBanana(int? appId, string friendlyName, int? durationMinutes = 45)
    {
        // Validate
        if (!appId.HasValue)
        {
            await RespondAsync(embed: Extensions.MakeErrorEmbed("You must specify a GameBanana app id."));
            return;
        }

        await DeferAsync();
        try
        {
            var provider = new GameBananaPackageProvider(appId.Value);
            var results = await provider.SearchAsync("", 0, 10);
            await AddSourceCommon(new SourceEntry(appId.Value), friendlyName, durationMinutes ?? 45);
        }
        catch (Exception e)
        {
            await HandleSourceError(e);
        }
    }

    private async Task HandleSourceError(Exception e)
    {
        await FollowupAsync(embed: Extensions.MakeErrorEmbed($"Failed to add source, maybe it didn't respond?\n" +
                                                            $"{e.Message}\n" +
                                                            $"{e.StackTrace}"));
    }

    private async Task AddSourceCommon(SourceEntry source, string friendlyName, int durationMinutes)
    {
        // Check what the scheduler would reject before anything is saved; a saved source that cannot be
        // scheduled would fail again at every startup. Job names must be unique, and removal matches them ignoring case.
        if (durationMinutes <= 0)
        {
            await FollowupAsync(embed: Extensions.MakeErrorEmbed("The refresh interval must be at least 1 minute."));
            return;
        }

        source.Enabled = true;
        source.FriendlyName = friendlyName;
        source.MinutesBetweenRefresh = durationMinutes;
        bool nameTaken;
        lock (_settings.Sources)
        {
            nameTaken = _settings.Sources.Any(x => x.FriendlyName.Equals(friendlyName, StringComparison.OrdinalIgnoreCase));
            if (!nameTaken)
                _settings.Sources.Add(source);
        }

        if (nameTaken)
        {
            await FollowupAsync(embed: Extensions.MakeErrorEmbed($"A source named {friendlyName} already exists."));
            return;
        }

        bool scheduled = false;
        try
        {
            await _indexBuilder.ScheduleSource(source);
            scheduled = true;
            await _settings.SaveAsync();
        }
        catch
        {
            // Undo both steps, so a failed save doesn't leave a job building an unsaved source that blocks a retry.
            lock (_settings.Sources)
                _settings.Sources.Remove(source);

            if (scheduled)
                await _indexBuilder.UnscheduleSourceAsync(source);

            throw;
        }

        await FollowupAsync(embed: Extensions.MakeSuccessEmbed($"Successfully added source!"));
        _logger.Information("Added a Source for building: {@source}", source);
    }
}