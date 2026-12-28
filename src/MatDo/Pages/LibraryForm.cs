using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatDo.Controls;
using MatDo.Core.Business;
using MatDo.Core.Models;
using MatDo.Dialogs;

namespace MatDo.Pages;

/// <summary>
/// Creates or edits a library in tabs: Allgemein (name and kind) and Verbindung (the folder, the share with its account, the folder of a cloud library, or
/// MatDo with the sign-in of this computer in the browser – no key copied by hand). Only the fields of the chosen kind show.
/// </summary>
public sealed class LibraryForm : UserControl
{
    private readonly PageFrame _frame = new(T("Neue Liste", "New list"));
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = T("Allgemein", "General") };
    private readonly TabItem _connectionTab = new() { Header = T("Verbindung", "Connection") };
    private readonly TextBox _name = new();
    private readonly ChoiceCards _kind = new(T("Art", "Type"), [
        new CardChoice("cloud", "cloud", "MatCloud", T("Die Liste deines MatCloud-Kontos (eine je Konto): auf all deinen Geräten gleich – auch offline.",
            "The list of your MatCloud account (one per account): the same on all your devices – also offline.")),
        new CardChoice("folder", "hard-drive", T("Ordner", "Folder"), T("Ein Ordner auf diesem Computer oder einem Laufwerk, nur hier.", "A folder on this computer or a drive, only here.")),
        new CardChoice("share", "network", T("Netzwerkfreigabe", "Network share"), T("Eine Freigabe auf der NAS (SMB) – mehrere Computer öffnen sie zugleich.",
            "A share on the NAS (SMB) – several computers open it at the same time.")),
        new CardChoice("matdo", "server", "MatDo", T("Die Aufgaben deines MatDo-Servers – auch Team-Projekte. MatDo Desktop arbeitet über dessen API.",
            "The tasks of your MatDo server – team projects too. MatDo Desktop works through its API.")),
    ]);
    private readonly StackPanel _folderPart = new();
    private readonly StackPanel _sharePart = new();
    private readonly StackPanel _matDoPart = new();
    private readonly TextBox _folder = new();
    private readonly MatDesktop.MatFormField _folderField;
    private readonly TextBox _share = new() { Watermark = T(@"\\nas\aufgaben  oder  smb://nas/aufgaben", @"\\nas\tasks  or  smb://nas/tasks") };
    private readonly TextBox _userName = new();
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly TextBox _serverUrl = new() { Watermark = "https://do.example.com" };
    private readonly Button _signIn = Ui.Button("globe", T("Im Browser anmelden", "Sign in in the browser"), "MatButton.Primary");
    private readonly Button _openInMatDo = Ui.Button("external", T("In MatDo öffnen", "Open in MatDo"));
    private readonly Border _codeCard = new() { IsVisible = false };
    private readonly TextBlock _code = new() { FontSize = MatTokens.Type.Fs2xl, FontWeight = FontWeight.SemiBold, LetterSpacing = 3 };
    private readonly TextBlock _account = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _save = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _delete = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");
    private string _accountName = "";
    private string? _token;
    private Guid? _id;
    private bool _onMatCloud;
    private CancellationTokenSource? _signingIn;

    public LibraryForm()
    {
        foreach (var (box, name) in new (Control, string)[] { (_name, T("Name", "Name")), (_folder, T("Ordner", "Folder")), (_share, T("Freigabe", "Share")), (_userName, T("Benutzername", "User name")), (_password, T("Passwort", "Password")), (_serverUrl, T("Adresse", "Address")), (_code, T("Code für die Anmeldung", "Sign-in code")) })
        {
            AutomationProperties.SetName(box, name);
        }

        _kind.SelectionChanged += (_, _) => ShowKind();
        var browse = Ui.Button("folder-open", T("Durchsuchen …", "Browse …"));
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.Click += async (_, _) =>
        {
            if (await FolderPicker.PickAsync(this, T("Ordner der Liste wählen", "Choose the list’s folder"), _folder.Text) is { } folder)
            {
                _folder.Text = folder;
                if (string.IsNullOrWhiteSpace(_name.Text))
                {
                    _name.Text = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }
        };

        _generalTab.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(LibraryInput.Name), T("Name", "Name"), _name, T("So heißt die Liste in MatDo, z. B. „Privat“.", "The list’s name in MatDo, e.g. “Personal”."), _generalTab),
                _fields.Add(nameof(LibraryInput.Kind), T("Art", "Type"), _kind, tab: _generalTab),
            },
        };

        _folderField = _fields.Add(nameof(LibraryInput.FolderPath), T("Ordner", "Folder"), new DockPanel { Children = { Ui.Docked(browse, Dock.Right), _folder } },
            T("Hier legt MatDo lesbare Ordner an: Projekte, Aufgaben, Erledigt, Labels – und .thixdo für das Änderungsprotokoll.",
                "MatDo creates readable folders here, named in German: Projekte, Aufgaben, Erledigt, Labels – and .thixdo for the change log."), _connectionTab);
        _folderPart.Children.Add(_folderField);
        _sharePart.Children.Add(_fields.Add(nameof(LibraryInput.ShareAddress), T("Freigabe", "Share"), _share,
            T("Jeder Computer mit derselben Freigabe sieht dieselbe Liste. Eine Datenbank liegt dort nicht – nur lesbare Dateien.",
                "Every computer with the same share sees the same list. There is no database there – only readable files."), _connectionTab));
        _sharePart.Children.Add(FormFields.Pair(
            _fields.Add(nameof(LibraryInput.UserName), T("Benutzername", "User name"), _userName, T("Leer: die Anmeldung von Windows bzw. macOS.", "Empty: the sign-in of Windows or macOS."), _connectionTab),
            _fields.Add(nameof(LibraryInput.Password), T("Passwort", "Password"), _password, T("Bleibt auf diesem Computer (verschlüsselt), nie in der Cloud.", "Stays on this computer (encrypted), never in the cloud."), _connectionTab)));
        var codeHint = new TextBlock { Text = T("Bestätige diesen Code im Browser. Die App verbindet sich, sobald du dort „Erlauben“ gewählt hast.", "Confirm this code in the browser. The app connects as soon as you have chosen “Allow” there."), TextWrapping = TextWrapping.Wrap }
            .Themed("MatText.Muted");
        var cancelSignIn = Ui.Button("x", T("Abbrechen", "Cancel"));
        cancelSignIn.Click += (_, _) => _signingIn?.Cancel();
        _code.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        _code.Use(TextBlock.FontFamilyProperty, "Mat.Mono");
        _codeCard.Child = new StackPanel { Spacing = 8, Children = { Ui.Text(T("Dein Code", "Your code"), "MatText.Muted"), _code, codeHint, new ActionBar { Children = { cancelSignIn } } } };
        _codeCard.Themed("MatCard");
        _codeCard.Margin = new Thickness(0, 8, 0, 8);
        _signIn.Click += async (_, _) => await SignInAsync();
        _openInMatDo.Margin = new Thickness(8, 0, 0, 0);
        _openInMatDo.IsEnabled = false;
        _openInMatDo.Click += (_, _) =>
        {
            if (LibraryService.WebUrl(_serverUrl.Text ?? "") is { } url)
            {
                Ui.OpenExternal(url);
            }
        };
        _serverUrl.TextChanged += (_, _) => _openInMatDo.IsEnabled = LibraryService.WebUrl(_serverUrl.Text ?? "") is not null;
        _account.Themed("MatText.Muted");
        _account.Margin = new Thickness(12, 0, 0, 0);
        _matDoPart.Children.Add(_fields.Add(nameof(LibraryInput.ServerUrl), T("Adresse von MatDo", "MatDo address"), _serverUrl, tab: _connectionTab));
        _matDoPart.Children.Add(_fields.Add(nameof(LibraryInput.Token), T("Anmeldung", "Sign-in"),
            new DockPanel { Children = { Ui.Docked(_signIn, Dock.Left), Ui.Docked(_openInMatDo, Dock.Left), _account } },
            T("Die App öffnet MatDo im Browser; dort meldest du dich an und erlaubst diesen Computer für dein Konto. Er bekommt einen eigenen Zugang, der verschlüsselt auf diesem Computer bleibt, nie in der Cloud. " +
              "In MatDo unter Einstellungen › Verbundene Apps trennst du ihn wieder.",
              "The app opens MatDo in the browser; there you sign in and allow this computer for your account. It gets its own access, which stays encrypted on this computer, never in the cloud. " +
              "You disconnect it again in MatDo under Settings › Connected apps."), _connectionTab));
        _matDoPart.Children.Add(_codeCard);
        _connectionTab.Content = new StackPanel { Spacing = 4, Children = { _folderPart, _sharePart, _matDoPart } };

        _tabs.Items.Add(_generalTab);
        _tabs.Items.Add(_connectionTab);
        _save.IsDefault = true;
        _save.Click += async (_, _) => await SaveAsync();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_id is { } id && LibraryService.Find(id) is { } library && await ConfirmDeleteAsync(this, library))
            {
                try
                {
                    LibraryService.Delete(id);
                    Closed?.Invoke(null);
                }
                catch (BusinessException exception)
                {
                    _frame.Message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };
        DetachedFromVisualTree += (_, _) => _signingIn?.Cancel();
        _frame.Body = PageFrame.FormBody(_tabs, 820);
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    /// <summary>Called with the saved library (null after removing it).</summary>
    public Action<Library?>? Closed { get; set; }

    internal TextBox NameBox => _name;

    internal TextBox FolderBox => _folder;

    internal ChoiceCards KindCards => _kind;

    internal TabControl Tabs => _tabs;

    internal Button SaveButton => _save;

    internal TextBox ServerUrlBox => _serverUrl;

    internal Button SignInButton => _signIn;

    internal Button OpenInMatDoButton => _openInMatDo;

    internal Border CodeCard => _codeCard;

    internal TextBlock CodeText => _code;

    internal TextBlock AccountText => _account;

    public static string IconOf(LibraryKind kind) => kind switch
    {
        LibraryKind.NetworkShare => "network",
        LibraryKind.MatDo => "server",
        LibraryKind.Cloud => "cloud",
        _ => "hard-drive",
    };

    public static string KindName(LibraryKind kind) => kind switch
    {
        LibraryKind.NetworkShare => T("Netzwerkfreigabe", "Network share"),
        LibraryKind.MatDo => "MatDo",
        LibraryKind.Cloud => "MatCloud",
        _ => T("Ordner", "Folder"),
    };

    internal static Task<bool> ConfirmDeleteAsync(Control owner, Library library) => ConfirmDialog.AskAsync(Ui.WindowOf(owner), F("„{0}“ entfernen?", "Remove “{0}”?", library.Name),
        T("MatDo vergisst die Liste auf diesem Computer (mit der Cloud auf allen). Die Aufgaben bleiben, wo sie sind – du kannst sie jederzeit wieder als Liste anlegen.",
            "MatDo forgets the list on this computer (with the cloud, on all of them). The tasks stay where they are – you can add them as a list again at any time."),
        T("Entfernen", "Remove"), isDestructive: true);

    public void Load(Guid? id)
    {
        _signingIn?.Cancel();
        _id = id;
        _token = null;
        _fields.Clear();
        _frame.Message.Hide();
        var library = id is { } known ? LibraryService.Find(known) : null;
        _onMatCloud = library is { IsOnMatCloud: true };
        _frame.TitleText.Text = library is null ? T("Neue Liste", "New list") : F("Liste „{0}“", "List “{0}”", library.Name);
        _frame.Subtitle = library is null ? "" : $"{KindName(library.Kind)} · {library.Address}";
        _name.Text = library?.Name ?? "";
        _kind.SelectedKey = library?.Kind switch
        {
            LibraryKind.NetworkShare => "share",
            LibraryKind.MatDo => "matdo",
            LibraryKind.Folder => "folder",
            LibraryKind.Cloud => "cloud",
            _ => CloudSyncService.IsConnected ? "cloud" : "folder",
        };
        _kind.IsEnabled = library is null;
        _folder.Text = library?.FolderPath ?? "";
        _folder.IsEnabled = library is not { Kind: LibraryKind.Cloud };
        _share.Text = library?.ShareAddress ?? "";
        _userName.Text = library?.UserName ?? "";
        _password.Text = "";
        _password.Watermark = library?.HasSecret == true && library.Kind == LibraryKind.NetworkShare ? T("gespeichert – leer lassen, um es zu behalten", "saved – leave empty to keep it") : "";
        _serverUrl.Text = library?.ServerUrl ?? "";
        _accountName = library?.AccountName ?? "";
        var signedIn = library is { HasSecret: true, Kind: LibraryKind.MatDo };
        _account.Text = signedIn ? (_accountName.Length > 0 ? F("Angemeldet als „{0}“.", "Signed in as “{0}”.", _accountName) : T("Angemeldet.", "Signed in.")) : T("Noch nicht angemeldet.", "Not signed in yet.");
        SetSignInLabel(signedIn ? T("Neu anmelden", "Sign in again") : T("Im Browser anmelden", "Sign in in the browser"));
        _delete.IsVisible = library is not null;
        _save.IsEnabled = _delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        if (AccessPolicy.IsConfigurationLocked)
        {
            _frame.Message.Show(T("Von deiner Organisation festgelegt: Listen können nicht geändert werden (Richtlinie LockConfiguration).",
                "Set by your organization: lists cannot be changed (policy LockConfiguration)."), InfoSeverity.Info);
        }

        _tabs.SelectedIndex = 0;
        ShowKind();
    }

    private LibraryKind Kind => _kind.SelectedKey switch
    {
        "share" => LibraryKind.NetworkShare,
        "matdo" => LibraryKind.MatDo,
        "cloud" => LibraryKind.Cloud,
        _ => LibraryKind.Folder,
    };

    private void ShowKind()
    {
        _folderPart.IsVisible = Kind is LibraryKind.Folder || (Kind == LibraryKind.Cloud && !_onMatCloud);
        _sharePart.IsVisible = Kind == LibraryKind.NetworkShare;
        _matDoPart.IsVisible = Kind == LibraryKind.MatDo;
        _folderField.Hint = Kind == LibraryKind.Cloud
            ? T("Leer: Dokumente/MatDo/<Name>. Hier liegt die lesbare Kopie; die MatCloud gleicht sie mit deinen anderen Geräten ab.",
                "Empty: Documents/MatDo/<name>. The readable copy lives here; MatCloud syncs it with your other devices.")
            : T("Hier legt MatDo lesbare Ordner an: Projekte, Aufgaben, Erledigt, Labels – und .thixdo für das Änderungsprotokoll.",
                "MatDo creates readable folders here, named in German: Projekte, Aufgaben, Erledigt, Labels – and .thixdo for the change log.");
        if (Kind == LibraryKind.Cloud && _onMatCloud)
        {
            _frame.Message.Show(T("Diese Liste liegt in MatDo auf deiner MatCloud. Der frühere Ordner bleibt als Sicherung.",
                "This list is in MatDo on your MatCloud. The former folder stays as a backup."), InfoSeverity.Info);
        }
        else if (Kind == LibraryKind.Cloud && !CloudSyncService.IsConnected)
        {
            _frame.Message.Show(T("Für eine MatCloud-Liste verbinde MatDo zuerst mit der MatCloud (Einstellungen › MatCloud).",
                "For a MatCloud list, first connect MatDo to MatCloud (Settings › MatCloud)."), InfoSeverity.Warning);
        }
        else if (Kind == LibraryKind.MatDo && !AccessPolicy.IsLibraryKindAllowed(LibraryKind.MatDo))
        {
            _frame.Message.Show(T("Von deiner Organisation festgelegt: Listen in MatDo sind ausgeschaltet (Richtlinie DisableMatDo).",
                "Set by your organization: lists in MatDo are turned off (policy DisableMatDo)."), InfoSeverity.Warning);
        }
        else
        {
            _frame.Message.Hide();
        }
    }

    private void SetSignInLabel(string text)
    {
        _signIn.Content = new IconLabel { Icon = "globe", Text = text };
        AutomationProperties.SetName(_signIn, text);
    }

    /// <summary>
    /// The sign-in of this computer: MatDo answers a code, the browser opens MatDo's page to allow it, MatDo asks until the person said yes and then
    /// checks the token it got (the app API answers with it).
    /// </summary>
    private async Task SignInAsync()
    {
        if (_signingIn is not null)
        {
            return;
        }

        _fields.Clear();
        _frame.Message.Hide();
        _signingIn = new CancellationTokenSource();
        _signIn.IsEnabled = false;
        var serverUrl = (_serverUrl.Text ?? "").Trim();
        try
        {
            var start = await LibraryService.StartMatDoSignInAsync(serverUrl, _signingIn.Token);
            _code.Text = start.UserCode;
            _codeCard.IsVisible = true;
            Ui.OpenExternal(start.VerificationUrl);
            var token = await LibraryService.WaitForMatDoSignInAsync(serverUrl, start, _signingIn.Token);
            var info = await LibraryService.CheckMatDoAsync(serverUrl, token.Token, _signingIn.Token);
            _token = token.Token;
            _accountName = info.Name.Length > 0 ? info.Name : token.AccountName ?? "";
            _account.Text = F("Angemeldet als {0}", "Signed in as {0}", _accountName) + (string.IsNullOrWhiteSpace(info.Email) ? "." : $" ({info.Email}).");
            SetSignInLabel(T("Neu anmelden", "Sign in again"));
            if (string.IsNullOrWhiteSpace(_name.Text))
            {
                _name.Text = "MatDo";
            }

            _frame.Message.Show(T("Angemeldet. Speichere die Liste, um sie zu öffnen.", "Signed in. Save the list to open it."), InfoSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            _frame.Message.Show(T("Die Anmeldung wurde abgebrochen.", "The sign-in was cancelled."), InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _codeCard.IsVisible = false;
            _signIn.IsEnabled = true;
            _signingIn.Dispose();
            _signingIn = null;
        }
    }

    private async Task SaveAsync()
    {
        _fields.Clear();
        _frame.Message.Hide();
        var input = new LibraryInput
        {
            Id = _id,
            Name = (_name.Text ?? "").Trim(),
            Kind = Kind,
            FolderPath = (_folder.Text ?? "").Trim(),
            ShareAddress = (_share.Text ?? "").Trim(),
            UserName = (_userName.Text ?? "").Trim(),
            Password = string.IsNullOrEmpty(_password.Text) ? null : _password.Text,
            ServerUrl = (_serverUrl.Text ?? "").Trim(),
            Token = Kind == LibraryKind.MatDo ? _token : null,
            AccountName = _accountName,
        };
        Library? library = null;
        if (!await PageActions.RunAsync(_frame.Message, () =>
            {
                library = LibraryService.Save(input);
                return Task.CompletedTask;
            }, fields: _fields) || library is null)
        {
            return;
        }

        _password.Text = "";
        _token = null;
        if (_id is null || LibraryService.Current?.Id == library.Id)
        {
            if (Ui.MainOf(this) is { } window)
            {
                await window.OpenLibraryAsync(library.Id);
            }
            else
            {
                await LibraryService.OpenAsync(library.Id);
            }
        }

        Closed?.Invoke(library);
    }
}
