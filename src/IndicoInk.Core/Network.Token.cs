namespace IndicoInk.Core;

public sealed partial class Network
{
    // Deck validation happens above Read. Scope the credential to the entire retry,
    // without changing what concurrent requests see on the same Network instance.
    private sealed class Trial(string origin, string token)
    {
        internal readonly string Origin = origin;
        internal string? Token = token;
        internal bool Verified;
    }

    private readonly AsyncLocal<Trial?> trial = new();
    private string? TrialKey(string origin) => trial.Value is { } t && t.Origin == origin ? t.Token : null;

    public async Task<T> WithToken<T>(
        Func<Task<T>> action,
        Func<KeyRequiredException, bool, Task<(string Token, bool Remember)?>> prompt,
        Action<string, string> save)
    {
        try { return await action(); }
        catch (KeyRequiredException denied)
        {
            var origin = denied.Origin.GetLeftPart(UriPartial.Authority);
            var original = readKey(origin);
            denied.Cancellation.ThrowIfCancellationRequested();
            var answer = await prompt(denied, !string.IsNullOrEmpty(original));
            if (answer is not { } choice || string.IsNullOrWhiteSpace(choice.Token))
                throw new OperationCanceledException();
            denied.Cancellation.ThrowIfCancellationRequested();
            var previous = trial.Value;
            var pending = new Trial(origin, choice.Token);
            trial.Value = pending;
            try
            {
                var result = await action();
                denied.Cancellation.ThrowIfCancellationRequested();
                // A cached file or browser verification can succeed without a token.
                // Also avoid replacing a credential changed while the prompt was open.
                if (choice.Remember && pending.Verified && readKey(origin) == original)
                    save(origin, choice.Token);
                return result;
            }
            finally
            {
                pending.Token = null;
                trial.Value = previous;
            }
        }
    }
}
