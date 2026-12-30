using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private async Task<(Preferences Preferences, string Key)?> ConfigureAgendaAI(CancellationToken ct)
    {
        var key = new PasswordBox { Header = "AI provider API key" };
        var endpoint = new TextBox { Header = "Responses API base URL", Text = Prefs.Endpoint };
        var model = new TextBox { Header = "Model", Text = Prefs.Model };
        var effort = new ComboBox
        {
            Header = "Reasoning effort",
            ItemsSource = new[] { "none", "low", "medium", "high", "xhigh", "max" },
            SelectedItem = Prefs.Effort,
        };
        var provider = Label("");
        var help = new HyperlinkButton
        {
            Content = "Get an OpenAI API key",
            NavigateUri = new Uri("https://platform.openai.com/api-keys"),
        };
        var advanced = new Expander
        {
            Header = "Advanced settings",
            Content = Column(endpoint, model, effort),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var dialog = new ContentDialog
        {
            Title = "Set up AI",
            Content = Scroll(Column(provider, help, key,
                Caption("IndicoInk stores the key on this device in Windows Credential Manager. You can remove it in Settings."),
                advanced, Caption("Saving opens a separate confirmation before the agenda is sent."))),
            PrimaryButtonText = "Save and continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        void Validate()
        {
            var uri = Links.Web(endpoint.Text.Trim());
            var valid = uri != null && uri.Query.Length == 0;
            var openAI = valid && uri!.GetLeftPart(UriPartial.Authority) == "https://api.openai.com";
            provider.Text = !valid ? "Enter an HTTPS or loopback base URL without a query."
                : openAI ? "Provider: OpenAI" : $"Use a key from {uri!.Authority} for this service.";
            help.Visibility = openAI ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = valid && !string.IsNullOrWhiteSpace(model.Text)
                && !string.IsNullOrWhiteSpace(key.Password);
        }
        endpoint.TextChanged += (_, _) => Validate();
        model.TextChanged += (_, _) => Validate();
        key.PasswordChanged += (_, _) => Validate();
        Validate();

        await dialogs.WaitAsync(ct);
        try
        {
            dialog.XamlRoot = root.XamlRoot;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return null;
            ct.ThrowIfCancellationRequested();
            var updated = Prefs with
            {
                Endpoint = Links.Web(endpoint.Text.Trim())!.AbsoluteUri.TrimEnd('/'),
                Model = model.Text.Trim(),
                Effort = effort.SelectedItem as string ?? Prefs.Effort,
            };
            var secret = key.Password.Trim();
            Credentials.Save(WebAgenda.Key(updated), secret);
            Prefs = updated;
            SavePrefs();
            return (updated, secret);
        }
        finally
        {
            key.Password = "";
            dialogs.Release();
        }
    }
}
