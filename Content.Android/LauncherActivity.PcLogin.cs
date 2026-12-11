using System;
using System.IO;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Content.Android.Launcher.UI;
using Path = System.IO.Path;

namespace Content.Android;

// PC-launcher style authentication gate (mirrors SS14.Launcher's
// MainWindowContent: when not logged in, the tab content is replaced by
// MainWindowLogin -> LoginView / AuthTfaView).
public sealed partial class LauncherActivity
{
    private const string AccountBaseUrl = "https://account.spacestation14.com/Identity/Account/";

    private bool IsLoggedIn()
    {
        var acc = _storage.GetActiveAccount();
        return (acc != null && !string.IsNullOrEmpty(acc.Token)) || _storage.Data.GuestMode;
    }

    private void ApplyAuthGate()
    {
        if (_contentRoot == null || _loginRoot == null)
            return;

        var loggedIn = IsLoggedIn();
        _contentRoot.Visibility = loggedIn ? ViewStates.Visible : ViewStates.Gone;
        _loginRoot.Visibility = loggedIn ? ViewStates.Gone : ViewStates.Visible;
        // PC replaces the whole TabControl (incl. tab strip) with the login view.
        if (_tabBar != null)
            _tabBar.Visibility = loggedIn ? ViewStates.Visible : ViewStates.Gone;
    }

    private TextView PcHeading(string text, float sizeSp = 17f)
    {
        var tv = new TextView(this)
        {
            Text = text,
            TextSize = sizeSp,
            Typeface = Typeface.DefaultBold,
            Gravity = GravityFlags.Center
        };
        tv.SetTextColor(LauncherTheme.Foreground);
        return tv;
    }

    private LinearLayout BuildPcLoginView()
    {
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(LauncherTheme.Background);

        var scroll = new ScrollView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        scroll.FillViewport = true;
        root.AddView(scroll);

        var center = new LinearLayout(this) { Orientation = Orientation.Vertical };
        center.SetGravity(GravityFlags.CenterHorizontal);
        center.SetPadding(LauncherTheme.Dp(24), LauncherTheme.Dp(28), LauncherTheme.Dp(24), LauncherTheme.Dp(20));
        center.LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        scroll.AddView(center);

        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        // PC LoginView caps inputs at MaxWidth=300.
        column.LayoutParameters = new LinearLayout.LayoutParams(
            LauncherTheme.Dp(380), ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.CenterHorizontal
        };
        center.AddView(column);

        // ---- Login form (LoginView.xaml) ----
        var loginForm = new LinearLayout(this) { Orientation = Orientation.Vertical };
        column.AddView(loginForm);

        loginForm.AddView(PcHeading(GetString(Resource.String.launcher_pc_login_title)));

        var loginError = new TextView(this) { TextSize = 12f, Gravity = GravityFlags.Center, Visibility = ViewStates.Gone };
        loginError.SetTextColor(LauncherTheme.DangerText);
        loginError.SetPadding(0, LauncherTheme.Dp(10), 0, 0);
        loginForm.AddView(loginError);

        var uInput = LauncherUiHelper.CreateInput(
            this,
            GetString(Resource.String.launcher_account_username),
            null,
            InputTypes.ClassText | InputTypes.TextVariationEmailAddress,
            ImeAction.Next);
        uInput.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(10)
        };
        loginForm.AddView(uInput);

        var pInput = LauncherUiHelper.CreateInput(
            this,
            GetString(Resource.String.launcher_account_password),
            null,
            InputTypes.ClassText | InputTypes.TextVariationPassword,
            ImeAction.Done);
        pInput.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(4)
        };
        loginForm.AddView(pInput);

        var showPw = new CheckBox(this)
        {
            Text = GetString(Resource.String.launcher_pc_show_password),
            TextSize = 12f,
            Gravity = GravityFlags.Center
        };
        showPw.SetTextColor(LauncherTheme.Foreground);
        showPw.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(4),
            Gravity = GravityFlags.CenterHorizontal
        };
        showPw.CheckedChange += (_, _) =>
        {
            pInput.InputType = InputTypes.ClassText |
                (showPw.Checked ? InputTypes.TextVariationVisiblePassword : InputTypes.TextVariationPassword);
            try { pInput.SetSelection(pInput.Text?.Length ?? 0); } catch { }
        };
        loginForm.AddView(showPw);

        var loginBtnRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        loginBtnRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(16)
        };
        loginForm.AddView(loginBtnRow);

        var forgotBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_pc_forgot_password),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, false, 36, 3f);
        forgotBtn.Click += (_, _) => OpenUrl(AccountBaseUrl + "ForgotPassword");
        loginBtnRow.AddView(forgotBtn);

        var rowSpacer = new View(this);
        rowSpacer.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1f);
        loginBtnRow.AddView(rowSpacer);

        var loginBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_sign_in),
            LauncherTheme.ControlHigh, Color.White, null, 12.5f, true, 36, 3f);
        loginBtn.SetPadding(LauncherTheme.Dp(18), 0, LauncherTheme.Dp(18), 0);
        loginBtn.Enabled = false;
        loginBtnRow.AddView(loginBtn);

        var resendBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_pc_resend_confirmation),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11.5f, false, 34, 3f);
        resendBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(4)
        };
        resendBtn.Click += (_, _) => OpenUrl(AccountBaseUrl + "ResendEmailConfirmation");
        loginForm.AddView(resendBtn);

        var registerBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_register),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 13f, true, 40, 3f);
        registerBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(28)
        };
        registerBtn.Click += (_, _) => OpenUrl(AccountBaseUrl + "Register");
        loginForm.AddView(registerBtn);

        void SetLoginBusy(bool busy, string? error = null)
        {
            uInput.Enabled = !busy;
            pInput.Enabled = !busy;
            showPw.Enabled = !busy;
            forgotBtn.Enabled = !busy;
            resendBtn.Enabled = !busy;
            registerBtn.Enabled = !busy;
            loginBtn.Enabled = !busy && !string.IsNullOrEmpty(uInput.Text) && !string.IsNullOrEmpty(pInput.Text);
            loginBtn.Text = busy
                ? GetString(Resource.String.launcher_signing_in)
                : GetString(Resource.String.launcher_sign_in);
            if (error != null)
            {
                loginError.Text = error;
                loginError.Visibility = ViewStates.Visible;
            }
            else if (!busy)
            {
                loginError.Visibility = ViewStates.Gone;
            }
        }

        void RefreshLoginValidity()
        {
            loginBtn.Enabled = !string.IsNullOrEmpty(uInput.Text) && !string.IsNullOrEmpty(pInput.Text);
        }

        uInput.TextChanged += (_, _) => RefreshLoginValidity();
        pInput.TextChanged += (_, _) => RefreshLoginValidity();
        uInput.EditorAction += (_, e) =>
        {
            if (e.ActionId == ImeAction.Next ||
                (e.Event?.KeyCode == Keycode.Enter && e.Event.Action == KeyEventActions.Down))
            {
                pInput.RequestFocus();
            }
        };
        pInput.EditorAction += (_, e) =>
        {
            if (e.ActionId == ImeAction.Done || e.ActionId == ImeAction.Go ||
                (e.Event?.KeyCode == Keycode.Enter && e.Event.Action == KeyEventActions.Down))
            {
                loginBtn.PerformClick();
            }
        };

        // ---- TFA form (AuthTfaView.xaml) ----
        var tfaForm = new LinearLayout(this) { Orientation = Orientation.Vertical, Visibility = ViewStates.Gone };
        column.AddView(tfaForm);

        tfaForm.AddView(PcHeading(GetString(Resource.String.launcher_pc_tfa_title)));

        var tfaMessage = new TextView(this)
        {
            Text = GetString(Resource.String.launcher_pc_tfa_message),
            TextSize = 12f,
            Gravity = GravityFlags.Center
        };
        tfaMessage.SetTextColor(LauncherTheme.SubText);
        tfaMessage.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(8), LauncherTheme.Dp(12), 0);
        tfaForm.AddView(tfaMessage);

        var tfaError = new TextView(this) { TextSize = 12f, Gravity = GravityFlags.Center, Visibility = ViewStates.Gone };
        tfaError.SetTextColor(LauncherTheme.DangerText);
        tfaError.SetPadding(0, LauncherTheme.Dp(10), 0, 0);
        tfaForm.AddView(tfaError);

        var codeInput = LauncherUiHelper.CreateInput(
            this,
            GetString(Resource.String.launcher_account_2fa),
            null,
            InputTypes.ClassNumber,
            ImeAction.Done);
        codeInput.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(20)
        };
        tfaForm.AddView(codeInput);

        var tfaBtnRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        tfaBtnRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(20)
        };
        tfaForm.AddView(tfaBtnRow);

        var recoveryBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_pc_tfa_recovery),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, false, 36, 3f);
        recoveryBtn.Click += (_, _) => OpenUrl(AccountBaseUrl + "Manage");
        tfaBtnRow.AddView(recoveryBtn);

        var tfaSpacer = new View(this);
        tfaSpacer.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1f);
        tfaBtnRow.AddView(tfaSpacer);

        var tfaConfirmBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_pc_tfa_confirm),
            LauncherTheme.ControlHigh, Color.White, null, 12.5f, true, 36, 3f);
        tfaConfirmBtn.SetPadding(LauncherTheme.Dp(18), 0, LauncherTheme.Dp(18), 0);
        tfaConfirmBtn.Enabled = false;
        tfaBtnRow.AddView(tfaConfirmBtn);

        var tfaCancelBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_cancel),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, false, 36, 3f);
        tfaCancelBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(4)
        };
        tfaCancelBtn.Click += (_, _) =>
        {
            tfaForm.Visibility = ViewStates.Gone;
            loginForm.Visibility = ViewStates.Visible;
            codeInput.Text = string.Empty;
            tfaError.Visibility = ViewStates.Gone;
        };
        tfaForm.AddView(tfaCancelBtn);

        bool IsValidTfaCode(string? code)
        {
            var trimmed = code?.Trim() ?? string.Empty;
            if (trimmed.Length != 6)
                return false;
            foreach (var chr in trimmed)
            {
                if (!char.IsDigit(chr))
                    return false;
            }
            return true;
        }

        codeInput.TextChanged += (_, _) => tfaConfirmBtn.Enabled = IsValidTfaCode(codeInput.Text);
        codeInput.EditorAction += (_, e) =>
        {
            if (e.ActionId == ImeAction.Done || e.ActionId == ImeAction.Go ||
                (e.Event?.KeyCode == Keycode.Enter && e.Event.Action == KeyEventActions.Down))
            {
                tfaConfirmBtn.PerformClick();
            }
        };

        // ---- Auth attempts (shared by login + TFA forms) ----
        async void AttemptAuth(string? code)
        {
            HideKeyboard(codeInput);
            SetLoginBusy(true);
            tfaConfirmBtn.Enabled = false;
            tfaConfirmBtn.Text = GetString(Resource.String.launcher_signing_in);
            try
            {
                var res = await _authClient.AuthenticateAsync(uInput.Text ?? "", pInput.Text ?? "", code);
                if (res.Success && res.Account != null)
                {
                    _storage.SetGuestMode(false);
                    _storage.AddOrUpdateAccount(res.Account);
                    try
                    {
                        var authFile = Path.Combine(FilesDir?.AbsolutePath ?? "", "auth.json");
                        var json = System.Text.Json.JsonSerializer.Serialize(new
                        {
                            token = res.Account.Token,
                            username = res.Account.Username,
                            userId = res.Account.UserId
                        });
                        File.WriteAllText(authFile, json);
                    }
                    catch { }

                    UpdateAccountButton();
                    Toast.MakeText(this, FormatText(Resource.String.launcher_account_logged_in, res.Account.Username), ToastLength.Short)?.Show();
                }
                else if (res.TfaRequired)
                {
                    loginForm.Visibility = ViewStates.Gone;
                    tfaForm.Visibility = ViewStates.Visible;
                    codeInput.RequestFocus();
                }
                else
                {
                    var error = res.ErrorMessage ?? GetString(Resource.String.launcher_account_error);
                    if (tfaForm.Visibility == ViewStates.Visible)
                    {
                        tfaError.Text = error;
                        tfaError.Visibility = ViewStates.Visible;
                    }
                    else
                    {
                        loginError.Text = error;
                        loginError.Visibility = ViewStates.Visible;
                    }
                }
            }
            finally
            {
                SetLoginBusy(false);
                tfaConfirmBtn.Text = GetString(Resource.String.launcher_pc_tfa_confirm);
                tfaConfirmBtn.Enabled = IsValidTfaCode(codeInput.Text);
            }
        }

        loginBtn.Click += (_, _) => AttemptAuth(null);
        tfaConfirmBtn.Click += (_, _) =>
        {
            if (IsValidTfaCode(codeInput.Text))
                AttemptAuth(codeInput.Text?.Trim());
        };

        // ---- Guest alternative (mobile-only; PC launcher has no guest mode) ----
        var guestTitle = LauncherUiHelper.CreateSectionTitle(this, GetString(Resource.String.launcher_guest_alternative), 24, 6);
        column.AddView(guestTitle);

        var guestInput = LauncherUiHelper.CreateInput(
            this,
            GetString(Resource.String.launcher_guest_name_input),
            _storage.Data.GuestUsername,
            InputTypes.ClassText,
            ImeAction.Done);
        column.AddView(guestInput);

        var guestBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_play_guest),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, true, 36, 3f);
        guestBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(8)
        };
        guestBtn.Click += (_, _) =>
        {
            HideKeyboard(guestInput);
            _storage.SetGuestUsername(string.IsNullOrWhiteSpace(guestInput.Text) ? "AndroidPlayer" : guestInput.Text);
            _storage.SetGuestMode(true);
            UpdateAccountButton();
            Toast.MakeText(this, GetString(Resource.String.launcher_guest_saved), ToastLength.Short)?.Show();
        };
        guestInput.EditorAction += (_, e) =>
        {
            if (e.ActionId == ImeAction.Done || e.ActionId == ImeAction.Go ||
                (e.Event?.KeyCode == Keycode.Enter && e.Event.Action == KeyEventActions.Down))
            {
                guestBtn.PerformClick();
            }
        };
        column.AddView(guestBtn);

        // ---- Bottom stripe (MainWindowLogin: stripeback edge + bottom bar) ----
        var edge = new View(this);
        edge.SetBackgroundColor(Color.ParseColor("#525252"));
        edge.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(2));
        root.AddView(edge);

        var stripe = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        stripe.SetBackgroundColor(LauncherTheme.HeaderBackground);
        stripe.SetPadding(LauncherTheme.Dp(8), LauncherTheme.Dp(6), LauncherTheme.Dp(8), LauncherTheme.Dp(6));
        root.AddView(stripe);

        var logsBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_logs),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, false, 32, 3f);
        logsBtn.Click += (_, _) => ShowCrashReporterDialog();
        stripe.AddView(logsBtn);

        var stripeSpacer = new View(this);
        stripeSpacer.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1f);
        stripe.AddView(stripeSpacer);

        var sandboxBtn = LauncherUiHelper.CreateButton(this,
            GetString(Resource.String.launcher_offline_sandbox),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, false, 32, 3f);
        sandboxBtn.Click += (_, _) => ShowSandboxDialog();
        stripe.AddView(sandboxBtn);

        return root;
    }
}
