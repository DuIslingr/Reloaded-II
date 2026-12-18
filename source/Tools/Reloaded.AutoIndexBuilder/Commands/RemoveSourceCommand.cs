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
        // The removal is recorded in PendingRemovals, saved with the source's absence, until an index without its
        // packages has been published; a removal that failed to publish (e.g. of the last source, which no other
        // build cleans up) is retried by running /remove again, or on the next start.
        SourceEntry? source;
        string? pendingName;
        bool addedPending = false;
        lock (_settings.Sources)
        {
            source = _settings.Sources.FirstOrDefault(x => x.FriendlyName.Equals(sourceName, StringComparison.OrdinalIgnoreCase));
            if (source != null)
            {
                _settings.Sources.Remove(source);
                addedPending = !_settings.PendingRemovals.Any(x => x.Equals(source.FriendlyName, StringComparison.OrdinalIgnoreCase));
                if (addedPending)
                    _settings.PendingRemovals.Add(source.FriendlyName);
            }

            pendingName = source?.FriendlyName ?? _settings.PendingRemovals.FirstOrDefault(x => x.Equals(sourceName, StringComparison.OrdinalIgnoreCase));
        }

        if (pendingName == null)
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
        }
        catch (Exception e)
        {
            // Nothing was removed yet: put the source back, so the settings in memory match the file.
            if (source != null)
            {
                lock (_settings.Sources)
                {
                    if (addedPending)
                        _settings.PendingRemovals.RemoveAll(x => x.Equals(source.FriendlyName, StringComparison.OrdinalIgnoreCase));

                    if (!_settings.Sources.Any(x => x.FriendlyName.Equals(source.FriendlyName, StringComparison.OrdinalIgnoreCase)))
                        _settings.Sources.Add(source);
                }
            }

            await FollowupAsync(embed: Extensions.MakeErrorEmbed($"Failed to remove source {sourceName}, try again.\n{e.Message}"));
            return;
        }

        try
        {
            await _indexBuilder.RemoveSourceAsync(pendingName);
        }
        catch (Exception e)
        {
            await FollowupAsync(embed: Extensions.MakeErrorEmbed($"Source {pendingName} was removed, but publishing the index without it failed. " +
                                                                 $"Run /remove {pendingName} again to retry; it is also retried on the next start.\n{e.Message}"));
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
            // Removals that failed to publish can be retried too.
            List<string> sources;
            lock (settings.Sources)
                sources = settings.Sources.Select(x => x.FriendlyName).Concat(settings.PendingRemovals).ToList();

            if (string.IsNullOrEmpty(test))
            {
                var results = sources.Select(x => new AutocompleteResult(x, x));
                return Task.FromResult(AutocompletionResult.FromSuccess(results.Take(25)));
            }
            else
            {
                // Note: This could be optimised.
                var results = sources.Where(x => x.Contains(test, StringComparison.OrdinalIgnoreCase))
                                      .OrderBy(name => name)
                                      .Select(x => new AutocompleteResult(x, x));

                return Task.FromResult(AutocompletionResult.FromSuccess(results.Take(25)));
            }
        }
    }
}