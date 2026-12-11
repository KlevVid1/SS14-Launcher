using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Content.Android.Launcher.Storage;
using Content.Android.Launcher.UI;
using Content.Android.Launcher.Utility;

namespace Content.Android;

// PC-launcher shell: header, gold line, bottom tab strip (Home/Servers/News/Options)
// and the per-tab pages, mirroring SS14.Launcher's MainWindowContent + tab views.
public sealed partial class LauncherActivity
{
    private const string NewsFeedUrl = "https://spacestation14.com/post/index.xml";

    private LinearLayout? _pageHome;
    private LinearLayout? _pageServers;
    private LinearLayout? _pageNews;
    private LinearLayout? _pageOptions;

    private ScrollView? _homeScroll;
    private ScrollView? _serversScroll;
    private ScrollView? _newsScroll;

    private LinearLayout? _homeListLayout;
    private LinearLayout? _serversListLayout;
    private LinearLayout? _newsListLayout;

    private LinearLayout? _tabBar;
    private Button? _tabHomeBtn;
    private Button? _tabServersBtn;
    private Button? _tabNewsBtn;
    private Button? _tabOptionsBtn;

    private TextView? _newsStatusText;
    private bool _newsLoaded;
    private bool _newsLoading;

    // ---- Tab strip (PC TabItem: selected #CC3E6C45, unselected transparent) ----

    private Button CreatePcTabButton(string text, Tab tab)
    {
        var btn = new Button(this)
        {
            Text = text,
            TextSize = 12
        };
        btn.SetAllCaps(false);
        btn.SetMinWidth(0);
        btn.SetMinimumWidth(0);
        btn.SetMinHeight(0);
        btn.SetMinimumHeight(0);
        btn.SetPadding(LauncherTheme.Dp(16), 0, LauncherTheme.Dp(16), 0);
        btn.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, LauncherTheme.Dp(32))
        {
            RightMargin = LauncherTheme.Dp(2)
        };
        btn.Click += (_, _) => SwitchTab(tab);
        ApplyPcTabStyle(btn, false);
        return btn;
    }

    private void ApplyPcTabStyle(Button? btn, bool active)
    {
        if (btn == null)
            return;

        btn.SetTextColor(active ? Color.White : LauncherTheme.Foreground);
        btn.Background = active
            ? LauncherTheme.CreateBox(Color.ParseColor("#CC3E6C45"), 2)
            : LauncherTheme.CreateBox(Color.Transparent, 2);
        btn.Elevation = 0;
    }

    private void SwitchTab(Tab tab)
    {
        _activeTab = tab;
        _expandedServerAddress = null;

        if (_pageHome != null)
            _pageHome.Visibility = tab == Tab.Home ? ViewStates.Visible : ViewStates.Gone;
        if (_pageServers != null)
            _pageServers.Visibility = tab == Tab.Servers ? ViewStates.Visible : ViewStates.Gone;
        if (_pageNews != null)
            _pageNews.Visibility = tab == Tab.News ? ViewStates.Visible : ViewStates.Gone;
        if (_pageOptions != null)
            _pageOptions.Visibility = tab == Tab.Options ? ViewStates.Visible : ViewStates.Gone;

        ApplyPcTabStyle(_tabHomeBtn, tab == Tab.Home);
        ApplyPcTabStyle(_tabServersBtn, tab == Tab.Servers);
        ApplyPcTabStyle(_tabNewsBtn, tab == Tab.News);
        ApplyPcTabStyle(_tabOptionsBtn, tab == Tab.Options);

        RenderServerList();

        if (tab == Tab.Home)
            _ = RefreshFavoritesAsync();
        else if (tab == Tab.News)
            _ = LoadNewsAsync();
    }

    // ---- Pages ----

    private static LinearLayout.LayoutParams PageParams() =>
        new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);

    private View PageSeparator()
    {
        var v = new View(this);
        v.SetBackgroundColor(Color.ParseColor("#2e2e35")); // PC ScrollViewerSep
        v.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(1));
        return v;
    }

    private LinearLayout BuildHomePage(float density)
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.LayoutParameters = PageParams();

        _favoritesHeader = BuildFavoritesHeader();
        page.AddView(_favoritesHeader);
        page.AddView(PageSeparator());

        _homeScroll = new ScrollView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f),
            FillViewport = true
        };
        _homeListLayout = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _homeScroll.AddView(_homeListLayout);
        page.AddView(_homeScroll);

        page.AddView(PageSeparator());

        // PC HomePageView footer: Direct Connect / Run content bundle.
        var footer = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        footer.SetPadding(LauncherTheme.Dp(4), LauncherTheme.Dp(4), LauncherTheme.Dp(4), LauncherTheme.Dp(4));
        footer.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(40));

        var directBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_direct_connect),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, false, 32, 3f);
        directBtn.Click += (_, _) => ShowDirectConnectDialog();
        footer.AddView(directBtn);

        var bundleBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_run_bundle),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, false, 32, 3f);
        bundleBtn.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, LauncherTheme.Dp(32))
        {
            LeftMargin = LauncherTheme.Dp(4)
        };
        bundleBtn.Click += (_, _) => ShowSandboxDialog();
        footer.AddView(bundleBtn);

        page.AddView(footer);
        return page;
    }

    private View BuildServerTableHeader(float density)
    {
        var tableHeader = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        tableHeader.SetBackgroundColor(LauncherTheme.HeaderBackground);
        tableHeader.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(4), LauncherTheme.Dp(12), LauncherTheme.Dp(4));

        tableHeader.AddView(CreateTableHeaderText(GetString(Resource.String.launcher_heading_name), 1f));
        tableHeader.AddView(CreateTableHeaderText(GetString(Resource.String.launcher_heading_time), 0.35f));
        tableHeader.AddView(CreateTableHeaderText(GetString(Resource.String.launcher_heading_players), 0.25f));
        tableHeader.AddView(CreateTableHeaderText(GetString(Resource.String.launcher_heading_connect), 0.3f));
        return tableHeader;
    }

    private LinearLayout BuildServersPage(float density)
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.LayoutParameters = PageParams();

        // PC ServerList shows ListText above the table.
        _statusCountText = new TextView(this)
        {
            Text = GetString(Resource.String.launcher_loading_servers),
            TextSize = 10
        };
        _statusCountText.SetTextColor(LauncherTheme.SubText);
        _statusCountText.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(2), LauncherTheme.Dp(12), LauncherTheme.Dp(2));
        page.AddView(_statusCountText);

        _serverTableHeader = BuildServerTableHeader(density);
        page.AddView(_serverTableHeader);
        page.AddView(PageSeparator());

        _serversScroll = new ScrollView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f),
            FillViewport = true
        };
        _serversListLayout = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _serversScroll.AddView(_serversListLayout);
        page.AddView(_serversScroll);

        page.AddView(PageSeparator());

        // PC ServerListTabView footer: search, filters toggle, refresh.
        var controlsRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        controlsRow.SetBackgroundColor(LauncherTheme.HeaderBackground);
        controlsRow.SetGravity(GravityFlags.CenterVertical);
        controlsRow.SetPadding(LauncherTheme.Dp(6), LauncherTheme.Dp(4), LauncherTheme.Dp(6), LauncherTheme.Dp(4));
        controlsRow.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(40));

        _searchInput = new EditText(this)
        {
            Hint = GetString(Resource.String.launcher_search_servers),
            TextSize = 12,
            InputType = InputTypes.ClassText,
            ImeOptions = (ImeAction)ImeFlags.NoExtractUi | ImeAction.Search
        };
        _searchInput.SetHintTextColor(LauncherTheme.ForegroundMuted);
        _searchInput.SetTextColor(LauncherTheme.Foreground);
        _searchInput.Background = LauncherTheme.CreateBox(LauncherTheme.PopupBackground, 3, LauncherTheme.ControlMid);
        _searchInput.SetPadding(LauncherTheme.Dp(10), LauncherTheme.Dp(4), LauncherTheme.Dp(10), LauncherTheme.Dp(4));
        _searchInput.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(32), 1f);
        _searchInput.TextChanged += (_, e) =>
        {
            _searchFilter = e?.Text?.ToString() ?? string.Empty;
            RenderServerList();
        };
        _searchInput.EditorAction += (_, e) =>
        {
            if (e.ActionId == ImeAction.Search || e.ActionId == ImeAction.Done ||
                (e.Event?.KeyCode == Keycode.Enter && e.Event.Action == KeyEventActions.Down))
            {
                HideKeyboard(_searchInput);
            }
        };
        controlsRow.AddView(_searchInput);

        var filterLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, LauncherTheme.Dp(32));
        filterLp.SetMargins(LauncherTheme.Dp(6), 0, LauncherTheme.Dp(6), 0);
        _filterBtn = LauncherUiHelper.CreateButton(this, GetString(Resource.String.launcher_filters), LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, true, 32, 3f);
        _filterBtn.SetPadding(LauncherTheme.Dp(10), 0, LauncherTheme.Dp(10), 0);
        _filterBtn.LayoutParameters = filterLp;
        _filterBtn.Click += (_, _) => ShowServerFilters();
        controlsRow.AddView(_filterBtn);

        var refreshBtn = LauncherUiHelper.CreateButton(this, "↻", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 14f, true, 32, 3f);
        refreshBtn.LayoutParameters = new LinearLayout.LayoutParams(LauncherTheme.Dp(34), LauncherTheme.Dp(32));
        refreshBtn.ContentDescription = GetString(Resource.String.launcher_refresh_servers);
        refreshBtn.SetPadding(0, 0, 0, 0);
        refreshBtn.Click += async (_, _) => await RefreshHubServersAsync();
        _serverControls = controlsRow;
        controlsRow.AddView(refreshBtn);

        page.AddView(controlsRow);
        return page;
    }

    private LinearLayout BuildNewsPage(float density)
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.LayoutParameters = PageParams();

        var headingRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        headingRow.SetGravity(GravityFlags.CenterVertical);
        headingRow.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(6), LauncherTheme.Dp(8), LauncherTheme.Dp(2));

        var heading = new TextView(this)
        {
            Text = GetString(Resource.String.launcher_news_recent),
            TextSize = 20,
            Typeface = Typeface.DefaultBold
        };
        heading.SetTextColor(LauncherTheme.NanoGold);
        heading.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        headingRow.AddView(heading);

        var refresh = LauncherUiHelper.CreateButton(this, "↻", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 14f, true, 30, 3f);
        refresh.ContentDescription = GetString(Resource.String.launcher_news_refresh);
        refresh.Click += async (_, _) =>
        {
            _newsLoaded = false;
            await LoadNewsAsync();
        };
        headingRow.AddView(refresh);
        page.AddView(headingRow);

        _newsStatusText = new TextView(this)
        {
            Text = GetString(Resource.String.launcher_news_loading),
            TextSize = 11
        };
        _newsStatusText.SetTextColor(LauncherTheme.SubText);
        _newsStatusText.SetPadding(LauncherTheme.Dp(12), 0, LauncherTheme.Dp(12), LauncherTheme.Dp(4));
        page.AddView(_newsStatusText);

        page.AddView(PageSeparator());
        _newsScroll = new ScrollView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f),
            FillViewport = true
        };
        _newsListLayout = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _newsListLayout.SetPadding(LauncherTheme.Dp(4), LauncherTheme.Dp(4), LauncherTheme.Dp(4), LauncherTheme.Dp(4));
        _newsScroll.AddView(_newsListLayout);
        page.AddView(_newsScroll);

        return page;
    }

    private async Task LoadNewsAsync()
    {
        if (_newsLoading || _newsLoaded || _newsListLayout == null)
            return;

        _newsLoading = true;
        _newsStatusText!.Text = GetString(Resource.String.launcher_news_loading);
        try
        {
            using var http = new HttpClient(new global::Xamarin.Android.Net.AndroidMessageHandler())
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"SS14.Android/{CurrentAppVersion}");

            var xml = await http.GetStringAsync(NewsFeedUrl);
            var doc = System.Xml.Linq.XDocument.Parse(xml);

            var entries = doc.Descendants("item")
                .Select(item => new
                {
                    Title = item.Element("title")?.Value?.Trim() ?? string.Empty,
                    Link = item.Element("link")?.Value?.Trim() ?? string.Empty
                })
                .Where(entry => entry.Title.Length > 0 && entry.Link.Length > 0)
                .Take(25)
                .ToList();

            if (entries.Count == 0)
            {
                entries = doc.Descendants()
                    .Where(el => el.Name.LocalName == "entry")
                    .Select(entry => new
                    {
                        Title = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value?.Trim() ?? string.Empty,
                        Link = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "link")?.Attribute("href")?.Value?.Trim() ?? string.Empty
                    })
                    .Where(entry => entry.Title.Length > 0 && entry.Link.Length > 0)
                    .Take(25)
                    .ToList();
            }

            if (_isDestroyed || _newsListLayout == null)
                return;

            RunOnUiThread(() =>
            {
                if (_isDestroyed || _newsListLayout == null)
                    return;

                _newsListLayout.RemoveAllViews();
                if (entries.Count == 0)
                {
                    _newsStatusText!.Text = GetString(Resource.String.launcher_news_empty);
                    return;
                }

                _newsStatusText!.Text = string.Empty;
                foreach (var entry in entries)
                {
                    var btn = LauncherUiHelper.CreateButton(this, entry.Title,
                        LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, false, 0, 3f);
                    btn.SetAllCaps(false);
                    btn.Gravity = GravityFlags.Start | GravityFlags.CenterVertical;
                    btn.SetPadding(LauncherTheme.Dp(10), LauncherTheme.Dp(8), LauncherTheme.Dp(10), LauncherTheme.Dp(8));
                    btn.LayoutParameters = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                    {
                        BottomMargin = LauncherTheme.Dp(4)
                    };
                    var url = entry.Link;
                    btn.Click += (_, _) => OpenUrl(url);
                    _newsListLayout.AddView(btn);
                }

                _newsLoaded = true;
            });
        }
        catch (Exception ex)
        {
            if (!_isDestroyed)
            {
                RunOnUiThread(() =>
                {
                    if (_newsStatusText != null)
                        _newsStatusText.Text = FormatText(Resource.String.launcher_news_error, ex.Message);
                });
            }
        }
        finally
        {
            _newsLoading = false;
        }
    }

    // ---- Direct Connect (PC DirectConnectDialog.xaml) ----

    private void ShowDirectConnectDialog()
    {
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding(LauncherTheme.Dp(16), LauncherTheme.Dp(8), LauncherTheme.Dp(16), LauncherTheme.Dp(8));

        var heading = new TextView(this)
        {
            Text = GetString(Resource.String.launcher_direct_connect_prompt),
            TextSize = 18,
            Typeface = Typeface.DefaultBold
        };
        heading.SetTextColor(LauncherTheme.NanoGold);
        body.AddView(heading);

        var address = LauncherUiHelper.CreateInput(this, "ss14://example.com:1212",
            string.IsNullOrWhiteSpace(_storage.Data.LastServer) ? "ss14://central.spacestation14.io:1212" : _storage.Data.LastServer,
            InputTypes.ClassText | InputTypes.TextVariationUri,
            ImeAction.Go);
        address.SetSingleLine();
        address.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(12)
        };
        body.AddView(address);

        var invalid = LauncherUiHelper.CreateBodyText(this, GetString(Resource.String.launcher_direct_invalid), 11, LauncherTheme.DangerText);
        invalid.SetPadding(0, LauncherTheme.Dp(4), 0, 0);
        invalid.Visibility = ViewStates.Gone;
        body.AddView(invalid);

        Dialog? dialog = null;
        async void TrySubmit()
        {
            HideKeyboard(address);
            var value = address.Text?.Trim() ?? string.Empty;
            if (!UriHelper.TryParseSs14Uri(value, out _) && !value.Contains(':') && !value.Contains('.'))
            {
                invalid.Visibility = ViewStates.Visible;
                return;
            }

            dialog?.Dismiss();
            await StartConnectingAsync(value);
        }

        var connect = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_connect_server),
            LauncherTheme.ControlHigh, Color.White, null, 12.5f, true, 36, 3f);
        connect.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(36))
        {
            TopMargin = LauncherTheme.Dp(10)
        };
        connect.Click += (_, _) => TrySubmit();
        address.EditorAction += (_, e) =>
        {
            if (e.ActionId == ImeAction.Go || e.ActionId == ImeAction.Done ||
                (e.Event?.KeyCode == Keycode.Enter && e.Event.Action == KeyEventActions.Down))
            {
                TrySubmit();
            }
        };
        body.AddView(connect);

        dialog = LauncherUiHelper.CreateThemedModal(this,
            GetString(Resource.String.launcher_direct_connect_title),
            body,
            [new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_cancel), LauncherTheme.ControlMid, LauncherTheme.Foreground, d =>
            {
                HideKeyboard(address);
                d.Dismiss();
            })],
            maxWidthDp: 460);
    }

    // ---- Options (PC OptionsTabView.xaml, adapted to mobile settings) ----

    private LinearLayout BuildOptionsPage(float density)
    {
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.LayoutParameters = PageParams();

        var scroll = new ScrollView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        var content = new LinearLayout(this) { Orientation = Orientation.Vertical };
        content.SetPadding(LauncherTheme.Dp(8), LauncherTheme.Dp(6), LauncherTheme.Dp(8), LauncherTheme.Dp(8));
        scroll.AddView(content);
        page.AddView(scroll);

        // Game folder (mobile-only: use local Steam/client files instead of downloads)
        var local = GameFolderStorage.GetLocalContent(this);
        _gameFolderButton = OptionsButton(
            FormatText(Resource.String.launcher_game_folder,
                local == null
                    ? GetString(Resource.String.launcher_game_folder_not_set)
                    : GameFolderStorage.GetFolderLabel(this) ?? GetString(Resource.String.launcher_game_folder_ready)),
            ShowGameFolderDialog);
        content.AddView(_gameFolderButton);
        content.AddView(OptionsDescription(GetString(Resource.String.launcher_game_folder_desc)));

        _useLocalContentCheck = new CheckBox(this)
        {
            Text = GetString(Resource.String.launcher_game_folder_use_local),
            TextSize = 13,
            Checked = local != null && GameFolderStorage.UseLocalContent(this),
            Enabled = local != null
        };
        _useLocalContentCheck.SetTextColor(LauncherTheme.Foreground);
        _useLocalContentCheck.SetPadding(LauncherTheme.Dp(4), LauncherTheme.Dp(6), LauncherTheme.Dp(4), 0);
        _useLocalContentCheck.CheckedChange += (_, e) => GameFolderStorage.SetUseLocalContent(this, e.IsChecked);
        content.AddView(_useLocalContentCheck);

        // Language selector (PC LanguageSelector)
        content.AddView(OptionsButton(
            FormatText(Resource.String.launcher_options_language, GetLauncherLanguageLabel()),
            ShowLauncherLanguageDialog));

        // Account settings (PC tab-options-account-settings)
        content.AddView(OptionsButton(GetString(Resource.String.launcher_options_account_settings),
            () => OpenUrl(AccountBaseUrl + "Manage")));
        content.AddView(OptionsDescription(GetString(Resource.String.launcher_options_account_settings_desc)));

        // Compatibility mode (PC tab-options-compatibility-mode)
        var prefs = GetSharedPreferences("ss14_mobile_config", FileCreationMode.Private);
        var compat = new CheckBox(this)
        {
            Text = GetString(Resource.String.launcher_options_compat_mode),
            TextSize = 13,
            Checked = prefs?.GetBoolean("display_compat", false) ?? false
        };
        compat.SetTextColor(LauncherTheme.Foreground);
        compat.SetPadding(LauncherTheme.Dp(4), LauncherTheme.Dp(6), LauncherTheme.Dp(4), 0);
        compat.CheckedChange += (_, e) =>
            prefs?.Edit()?.PutBoolean("display_compat", e.IsChecked)?.Apply();
        content.AddView(compat);
        content.AddView(OptionsDescription(GetString(Resource.String.launcher_options_compat_mode_desc)));

        // Mobile: controls/layout editor lives in its own dialog.
        content.AddView(OptionsButton(GetString(Resource.String.launcher_settings), ShowSettingsDialog));
        content.AddView(OptionsDescription(GetString(Resource.String.launcher_options_controls_desc)));

        content.AddView(OptionsButton(GetString(Resource.String.launcher_offline_sandbox), ShowSandboxDialog));
        content.AddView(OptionsButton(GetString(Resource.String.launcher_logs), ShowCrashReporterDialog));

        content.AddView(OptionsButton(GetString(Resource.String.launcher_options_clear_engines), () =>
            ConfirmClear(GetString(Resource.String.launcher_options_clear_engines), () =>
            {
                var freed = ContentCacheManager.ClearEngineCache(this);
                Toast.MakeText(this, FormatText(Resource.String.launcher_options_cleared_mb, freed / (1024.0 * 1024.0)), ToastLength.Short)?.Show();
            })));

        content.AddView(OptionsButton(GetString(Resource.String.launcher_options_clear_content), () =>
            ConfirmClear(GetString(Resource.String.launcher_options_clear_content), () =>
            {
                var freed = ContentCacheManager.ClearServerCache(this, _storage);
                Toast.MakeText(this, FormatText(Resource.String.launcher_options_cleared_mb, freed / (1024.0 * 1024.0)), ToastLength.Short)?.Show();
            })));

        return page;
    }

    private Button OptionsButton(string text, Action action)
    {
        var btn = LauncherUiHelper.CreateButton(this, text,
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12.5f, false, 36, 3f);
        btn.SetAllCaps(false);
        btn.Gravity = GravityFlags.Start | GravityFlags.CenterVertical;
        btn.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, LauncherTheme.Dp(36))
        {
            TopMargin = LauncherTheme.Dp(6)
        };
        btn.Click += (_, _) => action();
        return btn;
    }

    private TextView OptionsDescription(string text)
    {
        var tv = new TextView(this)
        {
            Text = text,
            TextSize = 11
        };
        tv.SetTextColor(LauncherTheme.SubText);
        tv.SetPadding(LauncherTheme.Dp(8), LauncherTheme.Dp(2), LauncherTheme.Dp(8), LauncherTheme.Dp(2));
        return tv;
    }

    private void ConfirmClear(string title, Action onConfirm)
    {
        LauncherUiHelper.CreateThemedModal(this, title,
            LauncherUiHelper.CreateBodyText(this, GetString(Resource.String.launcher_options_clear_confirm)),
            [
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_cancel), LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss()),
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_options_clear_go), LauncherTheme.ControlDanger, Color.White, d =>
                {
                    d.Dismiss();
                    onConfirm();
                })
            ],
            maxWidthDp: 420);
    }

    private string GetLauncherLanguageLabel()
    {
        var current = GetLauncherLanguage(this);
        var tag = current is "en" or "ru"
            ? current
            : (Resources?.Configuration?.Locales?.Get(0)?.Language == "ru" ? "ru" : "en");
        return tag == "ru"
            ? GetString(Resource.String.launcher_language_russian)
            : GetString(Resource.String.launcher_language_english);
    }
}
