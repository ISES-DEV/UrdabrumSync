using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using UrdabrumSync.Models.Settings;
using UrdabrumSync.Services;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Plugins;

namespace UrdabrumSync
{
    public class UrdabrumSyncPlugin : GenericPlugin
    {
        private static readonly Guid PluginId = Guid.Parse("7f5b17f1-6b5b-4cc4-b95f-1a8bf5e2f6bc");

        private readonly IPlayniteAPI api;
        private readonly UrdabrumSyncSettingsViewModel settingsViewModel;
        private readonly SyncCoordinator syncCoordinator;
        private CancellationTokenSource libraryDebounceCts;
        private CancellationTokenSource gameStoppedDebounceCts;

        public override Guid Id => PluginId;

        public UrdabrumSyncPlugin(IPlayniteAPI api) : base(api)
        {
            this.api = api;
            settingsViewModel = new UrdabrumSyncSettingsViewModel(this);
            syncCoordinator = new SyncCoordinator(api, settingsViewModel);

            Properties = new GenericPluginProperties
            {
                HasSettings = true
            };
        }

        public override ISettings GetSettings(bool firstRunSettings)
        {
            return settingsViewModel;
        }

        public override System.Windows.Controls.UserControl GetSettingsView(bool firstRunSettings)
        {
            return new Views.SyncSettingsView
            {
                DataContext = settingsViewModel
            };
        }

        public override IEnumerable<SidebarItem> GetSidebarItems()
        {
            if (!settingsViewModel.Settings.EnableSyncDevicesTab)
            {
                return new SidebarItem[0];
            }

            return new[]
            {
                new SidebarItem
                {
                    Title = "UrdabrumSync Info",
                    Icon = BuildSidebarSyncIcon(),
                    Type = SiderbarItemType.View,
                    Opened = () => new Views.SyncInfoPanel(syncCoordinator, OpenConflictPopupWindow)
                }
            };
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            return new[]
            {
                new MainMenuItem
                {
                    MenuSection = "@UrdabrumSync",
                    Description = "Manual Sync Now",
                    Action = actionArgs =>
                    {
                        _ = QueueSyncAsync(SyncTrigger.Manual);
                    }
                },
                new MainMenuItem
                {
                    MenuSection = "@UrdabrumSync",
                    Description = "Dump local copy",
                    Action = actionArgs =>
                    {
                        _ = Task.Run(async () => await syncCoordinator.RunManualDumpToSyncAsync());
                    }
                },
                new MainMenuItem
                {
                    MenuSection = "@UrdabrumSync",
                    Description = "Recompute All Images Import",
                    Action = actionArgs =>
                    {
                        _ = Task.Run(async () => await syncCoordinator.RunRecomputeAllImagesImportAsync());
                    }
                },
                new MainMenuItem
                {
                    MenuSection = "@UrdabrumSync",
                    Description = "Show Sync Status Devices Menu",
                    Action = actionArgs =>
                    {
                        Application.Current?.Dispatcher?.Invoke(OpenSyncStatusWindow);
                    }
                },
                new MainMenuItem
                {
                    MenuSection = "@UrdabrumSync",
                    Description = "Open Conflicts Review",
                    Action = actionArgs =>
                    {
                        Application.Current?.Dispatcher?.Invoke(OpenConflictPopupWindow);
                    }
                }
            };
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            if (settingsViewModel.Settings.OnStartup)
            {
                _ = QueueSyncAsync(SyncTrigger.OnStartup);
            }
        }

        public override void OnGameStopped(OnGameStoppedEventArgs args)
        {
            if (settingsViewModel.Settings.OnGameStopped)
            {
                gameStoppedDebounceCts?.Cancel();
                gameStoppedDebounceCts?.Dispose();
                gameStoppedDebounceCts = new CancellationTokenSource();
                _ = QueueSyncAsync(SyncTrigger.OnGameStopped, 2500, gameStoppedDebounceCts.Token);
            }
        }

        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args)
        {
            if (syncCoordinator.IsApplyingLocalChanges)
            {
                return;
            }

            if (!settingsViewModel.Settings.OnLibraryUpdatedDebounced)
            {
                return;
            }

            libraryDebounceCts?.Cancel();
            libraryDebounceCts?.Dispose();
            libraryDebounceCts = new CancellationTokenSource();
            var token = libraryDebounceCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(8), token);
                    if (!token.IsCancellationRequested)
                    {
                        await RunSyncAndNotifyAsync(SyncTrigger.OnLibraryUpdatedDebounced, token);
                    }
                }
                catch (TaskCanceledException)
                {
                }
            }, token);
        }

        public override void OnApplicationStopped(OnApplicationStoppedEventArgs args)
        {
            syncCoordinator.RunShutdownExport();
        }

        private async Task RunSyncAndNotifyAsync(SyncTrigger trigger, CancellationToken cancellationToken = default)
        {
            await syncCoordinator.RunSyncAsync(trigger, cancellationToken);

            if (syncCoordinator.PendingConflictCount <= 0)
            {
                api.Notifications.Remove("urdabrumSync_Conflicts");
                return;
            }

            api.Notifications.Add(new NotificationMessage(
                "urdabrumSync_Conflicts",
                $"{syncCoordinator.PendingConflictCount} conflicts detected. Click to review.",
                NotificationType.Info,
                () =>
                {
                    Application.Current?.Dispatcher?.Invoke(() =>
                    {
                        OpenConflictPopupWindow();
                    });
                }));
        }

        private Task QueueSyncAsync(SyncTrigger trigger, int delayMs = 0, CancellationToken cancellationToken = default)
        {
            return Task.Run(async () =>
            {
                try
                {
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, cancellationToken);
                    }

                    if (!cancellationToken.IsCancellationRequested)
                    {
                        await RunSyncAndNotifyAsync(trigger, cancellationToken);
                    }
                }
                catch (TaskCanceledException)
                {
                }
            }, cancellationToken);
        }

        internal void ShowRestartRequiredMessage()
        {
            api.Dialogs.ShowMessage(
                "Playnite restart is required to apply 'Show Sync Devices Tab' changes.",
                "urdabrumSync");
        }

        private void OpenSyncStatusWindow()
        {
            var window = api.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = false,
                ShowCloseButton = true
            });
            window.Title = "urdabrumSync Status";
            window.Width = 1000;
            window.Height = 640;
            window.MinWidth = 760;
            window.MinHeight = 460;
            window.Owner = api.Dialogs.GetCurrentAppWindow();
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Content = new Views.SyncInfoPanel(syncCoordinator, OpenConflictPopupWindow);
            window.ResizeMode = ResizeMode.CanResize;
            window.ShowInTaskbar = false;
            window.ShowDialog();
        }

        private void OpenConflictPopupWindow()
        {
            var window = api.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = true,
                ShowMaximizeButton = false,
                ShowCloseButton = true
            });
            window.Title = "urdabrumSync Conflicts";
            window.Width = 1200;
            window.Height = 760;
            window.MinWidth = 920;
            window.MinHeight = 560;
            window.Owner = api.Dialogs.GetCurrentAppWindow();
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Content = new Views.ConflictPopupWindow(syncCoordinator);
            window.ResizeMode = ResizeMode.CanResize;
            window.ShowInTaskbar = false;
            window.ShowDialog();
        }

        private static object BuildSidebarSyncIcon()
        {
            var iconColor = (Brush)new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EAF3FF"));
            var panel = new Grid
            {
                Width = 18,
                Height = 18,
                SnapsToDevicePixels = true
            };

            var leftDevice = new Border
            {
                Width = 6,
                Height = 8,
                CornerRadius = new CornerRadius(1),
                Background = iconColor,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(1, 0, 0, 0)
            };
            var rightDevice = new Border
            {
                Width = 6,
                Height = 8,
                CornerRadius = new CornerRadius(1),
                Background = iconColor,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 1, 0)
            };

            var arrowTop = new Polygon
            {
                Fill = iconColor,
                Points = new PointCollection
                {
                    new Point(6, 7),
                    new Point(11, 7),
                    new Point(10, 6),
                    new Point(12, 7.5),
                    new Point(10, 9),
                    new Point(11, 8),
                    new Point(6, 8)
                }
            };

            var arrowBottom = new Polygon
            {
                Fill = iconColor,
                Points = new PointCollection
                {
                    new Point(12, 10),
                    new Point(7, 10),
                    new Point(8, 9),
                    new Point(6, 10.5),
                    new Point(8, 12),
                    new Point(7, 11),
                    new Point(12, 11)
                }
            };

            panel.Children.Add(leftDevice);
            panel.Children.Add(rightDevice);
            panel.Children.Add(arrowTop);
            panel.Children.Add(arrowBottom);
            return panel;
        }
    }
}
