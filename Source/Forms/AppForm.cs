using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Microsoft.Win32;
using WindowsVirtualDesktopHelper.WindowsHotKeyAPI;

namespace WindowsVirtualDesktopHelper {
	public partial class AppForm : Form {

		private bool _startupDone = false;

		public AppForm() {
			// Init UI
			InitializeComponent();
		}



		#region Form Events

		protected override CreateParams CreateParams {
			get {
				CreateParams createParams = base.CreateParams;

				int WS_EX_NOACTIVATE = 0x08000000;
				int WS_EX_LAYERED = 0x80000;
				int WS_EX_TRANSPARENT = 0x20;
				createParams.ExStyle |= WS_EX_NOACTIVATE;
				createParams.ExStyle |= WS_EX_LAYERED;
				createParams.ExStyle |= WS_EX_TRANSPARENT;

				return createParams;
			}
		}

		// This form is only a host for the tray icons and the UI message pump; it must
		// NEVER be visible. The previous approach (WindowState=Minimized + layered styles)
		// did not actually prevent display: Windows could restore and repaint it on events
		// like session unlock, DPI/display changes, or an Explorer/taskbar restart, leaving a
		// stray "Windows Virtual Desktop Manager" dialog with no close button (ControlBox=false).
		// Overriding SetVisibleCore guarantees the window can never be shown, while still
		// creating its handle so Invoke(), the message pump, and the NotifyIcons keep working.
		protected override void SetVisibleCore(bool value) {
			if (!this.IsHandleCreated) this.CreateHandle(); // ensure handle for Invoke/pump/tray
			base.SetVisibleCore(false);                     // but never actually show it
		}

		// Because the form is never shown, the Load event no longer fires, so the startup
		// wiring that used to live in AppForm_Load now runs here, once the handle exists.
		protected override void OnHandleCreated(EventArgs e) {
			base.OnHandleCreated(e);
			if (_startupDone) return;
			_startupDone = true;
			StartUp();
		}

		private void StartUp() {
			App.Instance.ShowSplash();
			App.Instance.MonitorVDSwitch();
			App.Instance.MonitorSystemThemeSwitch();
			App.Instance.MonitorVDisplayCount();
			App.Instance.MonitorFGWindowName();
			App.Instance.MonitorFocusedWindow();

			// Update permanent overlay
			App.Instance.UpdateStatusOverlayWindows();

			App.Instance.UIUpdate();

			_refreshDelay.Interval = 1500;
			_refreshDelay.Tick += (sender, e) => {
				_refreshDelay.Stop();
				RefreshTrayIcons();
			};
			int seconds = Settings.GetInt("theme.icons.refreshIntervalSeconds");
			if (seconds > 0) {
				_refreshTimer.Interval = Math.Min(seconds, int.MaxValue / 1000) * 1000;
				_refreshTimer.Tick += (sender, e) => RefreshTrayIcons();
				_refreshTimer.Start();
			}

			SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
			SystemEvents.PowerModeChanged += PowerModeChanged;
			SystemEvents.SessionSwitch += SessionSwitch;
		}

		private void AppForm_Load(object sender, EventArgs e) {
			// Intentionally empty: startup now runs from OnHandleCreated (see SetVisibleCore).
		}

		private void AppForm_Shown(object sender, EventArgs e) {
			
		}

		private void AppForm_FormClosed(object sender, FormClosedEventArgs e) {
			_trayClosed = true;
			SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
			SystemEvents.PowerModeChanged -= PowerModeChanged;
			SystemEvents.SessionSwitch -= SessionSwitch;
			_refreshDelay.Dispose();
			_refreshTimer.Dispose();
			foreach (var target in _traySources.Keys) target.Icon.Dispose();
			_traySources.Clear();
		}

		private void AppForm_FormClosing(object sender, FormClosingEventArgs e) {
			if(e.CloseReason == CloseReason.UserClosing) {
				e.Cancel = true;
				Hide();
			} else if(e.CloseReason == CloseReason.ApplicationExitCall || e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing) {
				// Remove all notif icons
				notifyIconName.Visible = false;
				notifyIconNumber.Visible = false;
				notifyIconPrev.Visible = false;
				notifyIconNext.Visible = false;
			}
		}

		#endregion

		#region Tray Icon Refresh

		private readonly Dictionary<NotifyIcon, Icon> _traySources = new Dictionary<NotifyIcon, Icon>();
		private readonly Timer _refreshDelay = new Timer();
		private readonly Timer _refreshTimer = new Timer();
		private bool _trayClosed;

		internal void SetTrayIcon(NotifyIcon target, Icon source, bool forceResend = false) {
			if (_trayClosed) return;
			Icon previousSource;
			bool assigned = _traySources.TryGetValue(target, out previousSource);
			if (!forceResend && previousSource == source) return;

			// NotifyIcon ignores identical references. Only our clones belong to the form.
			var previous = assigned ? target.Icon : null;
			target.Icon = (Icon)source.Clone();
			if (previousSource != source) _traySources[target] = source;
			previous?.Dispose();
		}

		private void RefreshTrayIcons() {
			foreach (var pair in _traySources) {
				if (pair.Key.Visible) SetTrayIcon(pair.Key, pair.Value, true);
			}
		}

		private void DisplaySettingsChanged(object sender, EventArgs e) {
			ScheduleTrayRefresh();
		}

		private void PowerModeChanged(object sender, PowerModeChangedEventArgs e) {
			if (e.Mode == PowerModes.Resume) ScheduleTrayRefresh();
		}

		private void SessionSwitch(object sender, SessionSwitchEventArgs e) {
			if (e.Reason == SessionSwitchReason.SessionUnlock) ScheduleTrayRefresh();
		}

		private void ScheduleTrayRefresh() {
			if (!IsHandleCreated || _trayClosed) return;
			if (InvokeRequired) {
				try {
					BeginInvoke((Action)ScheduleTrayRefresh);
				} catch (InvalidOperationException) {
					// The handle was destroyed during shutdown.
				}
				return;
			}
			_refreshDelay.Stop();
			_refreshDelay.Start();
		}

		#endregion

		#region Menu and Icon Tray Events

		private void contextMenuStrip1_ItemClicked(object sender, ToolStripItemClickedEventArgs e) {
			if(e.ClickedItem.Tag.ToString() == "exit") App.Instance.Exit();
			else if(e.ClickedItem.Tag.ToString() == "settings") App.Instance.ShowSettings();
			else if(e.ClickedItem.Tag.ToString() == "about") App.Instance.ShowAbout();
			else if(e.ClickedItem.Tag.ToString() == "donate") App.Instance.OpenDonatePage();
		}

		private void notifyIconPrev_Click(object sender, EventArgs e) {
			App.Instance.SwitchDesktopBackward();
		}

		private void notifyIconNext_Click(object sender, EventArgs e) {
			App.Instance.SwitchDesktopForward();
		}

		private void notifyIconPrev_DoubleClick(object sender, EventArgs e) {
			//TODO: got to first desktop
		}

		private void notifyIconNext_DoubleClick(object sender, EventArgs e) {
			//TODO: go to last desktop
		}

		private void notifyIconName_MouseClick(object sender, MouseEventArgs e) {
			if(Settings.GetBool("feature.showDesktopNumberInIconTray.clickToOpenTaskView")) {
				if(e.Button == MouseButtons.Left) {
					// Already open?
					if(App.Instance.FGWindowHistory.Contains("Task View")) {
						// Do nothing
					} else {
						Util.OS.OpenTaskView();
					}
				}
			}
		}

		private void notifyIconNumber_MouseClick(object sender, MouseEventArgs e) {
			if (Settings.GetBool("feature.showDesktopNumberInIconTray.clickToOpenTaskView")) {
				if(e.Button == MouseButtons.Left) {
					// Already open?
					if(App.Instance.FGWindowHistory.Contains("Task View")) {
						// Do nothing
					} else {
						Util.OS.OpenTaskView();
					}
				}
			}
		}

		#endregion




	}
}
