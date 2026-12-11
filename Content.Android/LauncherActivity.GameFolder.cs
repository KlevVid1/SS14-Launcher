using System;
using System.IO;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using Content.Android.Launcher.Storage;
using Content.Android.Launcher.UI;

namespace Content.Android;

// "Game folder" selection: lets the user point at a folder with the game files
// (Steam install / copied client) and imports resources.zip or Resources/ into
// app storage, so servers can be launched without downloading content.
public sealed partial class LauncherActivity
{
    private const int RequestCodePickGameFolder = 1004;
    private const int RequestCodePickGameArchive = 1005;

    private Button? _gameFolderButton;
    private CheckBox? _useLocalContentCheck;

    // SAF ids look like "primary:Download/SS14Deep"; show just the last path component.
    private static string? CleanSafName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var value = global::Android.Net.Uri.Decode(raw) ?? raw;
        var colon = value.LastIndexOf(':');
        if (colon >= 0 && colon + 1 < value.Length)
            value = value[(colon + 1)..];
        var slash = value.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < value.Length)
            value = value[(slash + 1)..];
        return value.Length == 0 ? null : value;
    }

    private void PickGameFolder()
    {
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission |
                        ActivityFlags.GrantPersistableUriPermission |
                        ActivityFlags.GrantPrefixUriPermission);
        try
        {
            StartActivityForResult(intent, RequestCodePickGameFolder);
        }
        catch (Exception ex)
        {
            Toast.MakeText(this, FormatText(Resource.String.launcher_game_folder_picker_failed, ex.Message), ToastLength.Long)?.Show();
        }
    }

    private void PickGameArchive()
    {
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("*/*");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission |
                        ActivityFlags.GrantPersistableUriPermission);
        try
        {
            StartActivityForResult(intent, RequestCodePickGameArchive);
        }
        catch (Exception ex)
        {
            Toast.MakeText(this, FormatText(Resource.String.launcher_game_folder_picker_failed, ex.Message), ToastLength.Long)?.Show();
        }
    }

    private void HandleGameArchivePicked(Intent? data)
    {
        var uri = data?.Data;
        if (uri == null)
            return;

        try
        {
            ContentResolver?.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission);
        }
        catch
        {
        }

        var name = CleanSafName(uri.LastPathSegment) ?? "archive.zip";
        var progress = new ProgressDialog(this) { Indeterminate = true };
        progress.SetMessage(GetString(Resource.String.launcher_game_folder_importing));
        progress.SetCancelable(false);
        progress.Show();

        Task.Run(() =>
        {
            try
            {
                using var input = ContentResolver?.OpenInputStream(uri) ??
                                  throw new IOException("Cannot open selected archive");
                var imported = GameFolderStorage.ImportArchive(input, FilesDir?.AbsolutePath ?? string.Empty);
                GameFolderStorage.SaveSelection(this, uri, name, imported.Kind, imported.Path);
                GameFolderStorage.SetUseLocalContent(this, true);

                RunOnUiThread(() =>
                {
                    try { progress.Dismiss(); } catch { }
                    RefreshGameFolderUi();
                    Toast.MakeText(this, GetString(Resource.String.launcher_game_folder_imported), ToastLength.Long)?.Show();
                });
            }
            catch (Exception ex)
            {
                RunOnUiThread(() =>
                {
                    try { progress.Dismiss(); } catch { }
                    LauncherUiHelper.CreateThemedModal(this,
                        GetString(Resource.String.launcher_game_folder_import_failed),
                        LauncherUiHelper.CreateBodyText(this, ex.Message),
                        [new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_close), LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss())],
                        maxWidthDp: 480);
                });
            }
        });
    }

    private void HandleGameFolderPicked(Intent? data)
    {
        var treeUri = data?.Data;
        if (treeUri == null)
            return;

        try
        {
            ContentResolver?.TakePersistableUriPermission(treeUri, ActivityFlags.GrantReadUriPermission);
        }
        catch
        {
        }

        var displayName = CleanSafName(treeUri.LastPathSegment)
                          ?? GetString(Resource.String.launcher_game_folder_unknown);

        var loading = new ProgressDialog(this);
        loading.SetMessage(GetString(Resource.String.launcher_game_folder_scanning));
        loading.SetCancelable(false);
        loading.Show();

        Task.Run(() =>
        {
            var scan = GameFolderStorage.Scan(this, treeUri);
            RunOnUiThread(() =>
            {
                try { loading.Dismiss(); } catch { }

                if (!scan.Found)
                {
                    ShowGameFolderInvalidDialog(displayName);
                    return;
                }

                var message = FormatText(
                    scan.Kind == GameFolderStorage.ContentKind.Zip
                        ? Resource.String.launcher_game_folder_found_zip
                        : Resource.String.launcher_game_folder_found_dir,
                    scan.SourceName);

                LauncherUiHelper.CreateThemedModal(this,
                    GetString(Resource.String.launcher_game_folder_import_title),
                    LauncherUiHelper.CreateBodyText(this, message),
                    [
                        new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_cancel), LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss()),
                        new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_game_folder_import_go), LauncherTheme.ControlHigh, global::Android.Graphics.Color.White, d =>
                        {
                            d.Dismiss();
                            StartGameFolderImport(treeUri, displayName, scan);
                        })
                    ],
                    maxWidthDp: 520);
            });
        });
    }

    private void StartGameFolderImport(global::Android.Net.Uri treeUri, string displayName, GameFolderStorage.ScanResult scan)
    {
        var filesDir = FilesDir?.AbsolutePath;
        if (string.IsNullOrEmpty(filesDir))
            return;

        var progress = new ProgressDialog(this)
        {
            Indeterminate = true
        };
        progress.SetMessage(GetString(Resource.String.launcher_game_folder_importing));
        progress.SetCancelable(false);
        progress.Show();

        Task.Run(() =>
        {
            try
            {
                var imported = GameFolderStorage.Import(this, treeUri, scan, filesDir);
                GameFolderStorage.SaveSelection(this, treeUri, displayName, imported.Kind, imported.Path);
                GameFolderStorage.SetUseLocalContent(this, true);

                RunOnUiThread(() =>
                {
                    try { progress.Dismiss(); } catch { }
                    RefreshGameFolderUi();
                    Toast.MakeText(this, GetString(Resource.String.launcher_game_folder_imported), ToastLength.Long)?.Show();
                });
            }
            catch (Exception ex)
            {
                RunOnUiThread(() =>
                {
                    try { progress.Dismiss(); } catch { }
                    LauncherUiHelper.CreateThemedModal(this,
                        GetString(Resource.String.launcher_game_folder_import_failed),
                        LauncherUiHelper.CreateBodyText(this, ex.Message),
                        [new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_close), LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss())],
                        maxWidthDp: 480);
                });
            }
        });
    }

    private void ShowGameFolderInvalidDialog(string displayName)
    {
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.AddView(LauncherUiHelper.CreateBodyText(this,
            FormatText(Resource.String.launcher_game_folder_not_found, displayName)));

        LauncherUiHelper.CreateThemedModal(this,
            GetString(Resource.String.launcher_game_folder_title),
            body,
            [
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_cancel), LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss()),
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_game_folder_choose), LauncherTheme.ControlHigh, global::Android.Graphics.Color.White, d =>
                {
                    d.Dismiss();
                    PickGameFolder();
                })
            ],
            maxWidthDp: 560);
    }

    private void RefreshGameFolderUi()
    {
        if (_gameFolderButton != null)
        {
            var local = GameFolderStorage.GetLocalContent(this);
            var label = GameFolderStorage.GetFolderLabel(this);
            _gameFolderButton.Text = FormatText(Resource.String.launcher_game_folder,
                local == null
                    ? GetString(Resource.String.launcher_game_folder_not_set)
                    : label ?? GetString(Resource.String.launcher_game_folder_ready));
            var hasLocal = local != null;
            _gameFolderButton.SetTextColor(hasLocal ? LauncherTheme.SuccessText : LauncherTheme.Foreground);
        }

        if (_useLocalContentCheck != null)
        {
            var hasLocal = GameFolderStorage.GetLocalContent(this) != null;
            _useLocalContentCheck.Enabled = hasLocal;
            _useLocalContentCheck.Checked = hasLocal && GameFolderStorage.UseLocalContent(this);
        }
    }

    private void ShowGameFolderDialog()
    {
        var local = GameFolderStorage.GetLocalContent(this);
        var label = GameFolderStorage.GetFolderLabel(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };

        var status = LauncherUiHelper.CreateBodyText(this,
            local == null
                ? GetString(Resource.String.launcher_game_folder_desc)
                : FormatText(Resource.String.launcher_game_folder_status, label ?? "?",
                    local.Value.Kind == GameFolderStorage.ContentKind.Zip ? "resources.zip" : "Resources/"));
        status.SetTextIsSelectable(true);
        body.AddView(status);

        var chooseRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        chooseRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(36))
        {
            TopMargin = LauncherTheme.Dp(10)
        };
        body.AddView(chooseRow);

        Dialog? dialog = null;

        var choose = LauncherUiHelper.CreateButton(this, GetString(Resource.String.launcher_game_folder_choose),
            LauncherTheme.ControlHigh, global::Android.Graphics.Color.White, null, 12.5f, true, 36, 3f);
        choose.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(36), 1f);
        choose.Click += (_, _) =>
        {
            dialog?.Dismiss();
            PickGameFolder();
        };
        chooseRow.AddView(choose);

        var chooseZip = LauncherUiHelper.CreateButton(this, GetString(Resource.String.launcher_game_folder_choose_zip),
            LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, true, 36, 3f);
        chooseZip.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(36), 1f)
        {
            LeftMargin = LauncherTheme.Dp(6)
        };
        chooseZip.Click += (_, _) =>
        {
            dialog?.Dismiss();
            PickGameArchive();
        };
        chooseRow.AddView(chooseZip);

        if (local != null)
        {
            var clear = LauncherUiHelper.CreateButton(this, GetString(Resource.String.launcher_game_folder_clear),
                LauncherTheme.ControlDanger, global::Android.Graphics.Color.White, null, 12f, true, 34, 3f);
            clear.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(34))
            {
                TopMargin = LauncherTheme.Dp(6)
            };
            clear.Click += (_, _) =>
            {
                GameFolderStorage.Clear(this);
                RefreshGameFolderUi();
                dialog?.Dismiss();
                Toast.MakeText(this, GetString(Resource.String.launcher_game_folder_cleared), ToastLength.Short)?.Show();
            };
            body.AddView(clear);
        }

        dialog = LauncherUiHelper.CreateThemedModal(this,
            GetString(Resource.String.launcher_game_folder_title),
            body,
            [new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_close), LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss())],
            maxWidthDp: 560);
    }

    // First launch (after the disclaimer) asks once whether to pick the game folder.
    private void PromptGameFolderIfNeeded()
    {
        if (GameFolderStorage.WasPrompted(this) || GameFolderStorage.GetLocalContent(this) != null)
            return;

        // Show after the current dialog (e.g. disclaimer) is fully dismissed.
        new global::Android.OS.Handler(global::Android.OS.Looper.MainLooper!).PostDelayed(
            ShowGameFolderFirstRunPrompt, 600);
    }

    private void ShowGameFolderFirstRunPrompt()
    {
        if (_isDestroyed || GameFolderStorage.WasPrompted(this) || GameFolderStorage.GetLocalContent(this) != null)
            return;

        GameFolderStorage.MarkPrompted(this);

        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.AddView(LauncherUiHelper.CreateBodyText(this, GetString(Resource.String.launcher_game_folder_intro)));

        LauncherUiHelper.CreateThemedModal(this,
            GetString(Resource.String.launcher_game_folder_title),
            body,
            [
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_game_folder_skip), LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss()),
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_game_folder_choose_zip), LauncherTheme.ControlMid, LauncherTheme.Foreground, d =>
                {
                    d.Dismiss();
                    PickGameArchive();
                }),
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_game_folder_choose), LauncherTheme.ControlHigh, global::Android.Graphics.Color.White, d =>
                {
                    d.Dismiss();
                    PickGameFolder();
                })
            ],
            maxWidthDp: 620);
    }
}
