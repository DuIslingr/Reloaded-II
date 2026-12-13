namespace Reloaded.AutoIndexBuilder.Commands;

// Admin commands: hidden from DMs, where Discord does not apply DefaultMemberPermissions, and refused if run from one anyway.
[EnabledInDm(false)]
[RequireContext(ContextType.Guild)]
public class RemoveSourceCommand : InteractionModuleBase<SocketInteractionContext>
{
    private readonly Settings _settings;
    private readonly IndexBuilderService _indexBuilder;

    public RemoveSourceCommand(Settings settings, IndexBuilderService indexBuilder)
    {
        _settings = settings;
        _indexBuilder = indexBuilder;
    }

    [DefaultMemberPermissions(GuildPermission.Administrator)]
    [SlashCommand("remove", "Removes a specified source from the index.", false, RunMode.Async)]
    public async Task RemoveSource([Autocomplete(typeof(RemoveAutocompleteHandler))] string? sourceName)
    {
        SourceEntry? source;
        lock (_settings.Sources)
        {
            source = _settings.Sources.FirstOrDefault(x => x.FriendlyName.Equals(sourceName, StringComparison.OrdinalIgnoreCase));
            if (source != null)
                _settings.Sources.Remove(source);
        }

        if (source == null)
        {
            await RespondAsync(embed: Extensions.MakeErrorEmbed($"Source {sourceName} was not found!", "Source Not Found!"));
            return;
        }

        // Removing the source's packages from the published index involves git, which takes longer than
        // the 3 seconds Discord allows before the first response.
        await DeferAsync();
        try
        {
            await _settings.SaveAsync();
            await _indexBuilder.RemoveSourceAsync(source);
        }
        catch (Exception e)
        {
            // Put the source back so the removal can be retried; otherwise its job (if the save failed) or its
            // packages in the published index (if publishing failed, e.g. for the last source) would remain
            // with no way to remove them. Saving and unscheduling again on the retry is harmless.
            lock (_settings.Sources)
            {
                if (!_settings.Sources.Any(x => x.FriendlyName.Equals(source.FriendlyName, StringComparison.OrdinalIgnoreCase)))
                    _settings.Sources.Add(source);
            }

            await FollowupAsync(embed: Extensions.MakeErrorEmbed($"Failed to remove source {sourceName}, try again.\n{e.Message}"));
            return;
        }

        await FollowupAsync(embed: Extensions.MakeSuccessEmbed($"Source {sourceName} has been removed!", "Source Removed!"));
    }

    public class RemoveAutocompleteHandler : AutocompleteHandler
    {
        public override Task<AutocompletionResult> GenerateSuggestionsAsync(IInteractionContext context, IAutocompleteInteraction autocompleteInteraction, IParameterInfo parameter, IServiceProvider services)
        {
            var settings = services.GetRequiredService<Settings>();
            var test = autocompleteInteraction.Data.Current.Value.ToString();
            List<SourceEntry> sources;
            lock (settings.Sources)
                sources = settings.Sources.ToList();

            if (string.IsNullOrEmpty(test))
            {
                var results = sources.Select(x => new AutocompleteResult(x.FriendlyName, x.FriendlyName));
                return Task.FromResult(AutocompletionResult.FromSuccess(results.Take(25)));
            }
            else
            {
                // Note: This could be optimised.
                var results = sources.Where(x => x.FriendlyName.Contains(test, StringComparison.OrdinalIgnoreCase))
                                      .OrderBy(entry => entry.FriendlyName)
                                      .Select(x => new AutocompleteResult(x.FriendlyName, x.FriendlyName));

                return Task.FromResult(AutocompletionResult.FromSuccess(results.Take(25)));
            }
        }
    }
}