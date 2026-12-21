using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using RimWorld;
using UnityEngine;
using Verse;

namespace PortMobile
{
	/// <summary>
	/// A mouse and a keyboard, or fingers. On Android the phone's Java side keeps the list of external mice and
	/// keyboards (MainActivity.inputDevices, an InputDeviceListener: plugged in, paired, gone) and this class asks for
	/// it about once a second. iOS has no such list in the shim; there the real inputs speak for themselves, as the
	/// TouchRemote mod does on the PC: a finger, a real mouse, or a hardware key records when it was last used, and in
	/// the automatic mode the latest speaker wins. A paired but idle mouse or keyboard therefore does not take the
	/// screen away.
	///
	/// With a mouse connected the game's own pointer handling comes back:
	///   tooltips show under the pointer (Interface.BeforeTooltips took every tooltip away while no finger was down);
	///   a building, a drag and a landing spot are placed by the click, without the confirm buttons (Settings.PlaceConfirm);
	///   float menus and thing filters have the game's row spacing (TouchSizes);
	///   the on-screen left and right buttons for a finger are left out (MouseButtons): the mouse has its own.
	/// With a keyboard connected:
	///   a text field does not force the soft keyboard up (the input method shows it if the player wants it with a
	///   hardware keyboard), and search boxes keep the focus the game gives them when their window opens (Interface);
	///   the key wheel, the typing bar and the keys to tap in the key binding dialog are left out (KeyWheel, TypingBar,
	///   BindKeys).
	/// Fingers keep working meanwhile (a tap, a drag of the map, a pinch, a list). A double click of the mouse is the
	/// engine's in any case (DoubleTap widens it for fingers only). What belongs to the screen stays: the interface scale,
	/// windows and grids fitted to it, the camera's hole, the round corners, the research tree's vertical scrolling, and
	/// the larger time buttons (TimeControls.TimeButSize is read-only data, set once at the start: code compiled after
	/// that may hold it as a constant).
	///
	/// Options → Interface "操作方式": automatic (the default), touch, or mouse and keyboard (mobile.txt inputMode=auto,
	/// touch, mouse).
	/// </summary>
	internal static class InputMode
	{
		[DllImport("glfw")] private static extern int glfwAndroidInputDevices(byte[] text, int size);
		[DllImport("glfw")] private static extern void glfwAndroidLastDevices(out int mouse, out int key);

		private const string Auto = "auto", TouchOnly = "touch", MouseAndKeys = "mouse";

		private static string setting = Normalized(Settings.Get("inputMode", Auto));
		// Android keeps the connection list (below). iOS keeps the times at which the real sources were last used; the
		// callbacks run before Touch.Step, so the next frame's Update applies the change together with the UI state.
		private static bool mouseConnected, keyboardConnected, unavailable, announced;
		private static volatile bool fingerTouched;
		private static string devices = "";
		private static readonly byte[] buffer = new byte[1024];
		private static int nextPoll;
		private static bool lastAppliedMouse, lastAppliedKeyboard;
		private static double lastTouch, lastMouse, lastKeyboard;

		/// <summary>The player's explicit "mouse and keyboard" choice, as distinct from the automatic state.</summary>
		internal static bool MouseChosen => setting == MouseAndKeys;

		/// <summary>The game's own mouse handling (a mouse is connected, or chosen).</summary>
		public static bool Mouse => setting == MouseAndKeys || (setting == Auto && (UsesLastInput ? lastMouse > lastTouch : mouseConnected));

		/// <summary>The game's own keyboard handling (a keyboard is connected, or chosen).</summary>
		public static bool Keyboard => setting == MouseAndKeys || (setting == Auto && (UsesLastInput ? lastKeyboard > lastTouch : keyboardConnected));

		private static double Clock => Environment.TickCount64 / 1000.0;
		private static bool UsesLastInput => OperatingSystem.IsIOS();

		private static string Normalized(string value)
		{
			return value == TouchOnly || value == MouseAndKeys ? value : Auto;
		}

		/// <summary>Every frame, from Touch, before anything else of the touch layer: the devices, once a second.</summary>
		public static void Update()
		{
			if (UsesLastInput)
			{
				// The UIKit hooks already stamped the last real input; do the UI-side work on the game's frame.
				Apply(true);
				return;
			}
			if (unavailable || Time.frameCount < nextPoll)
			{
				return;
			}
			nextPoll = Time.frameCount + 60;
			string text;
			try
			{
				int length = glfwAndroidInputDevices(buffer, buffer.Length);
				text = length > 0 ? Encoding.UTF8.GetString(buffer, 0, Math.Min(length, buffer.Length)) : "";
			}
			catch (Exception e)
			{
				// An older APK (its GLFW has no such function): fingers, as before.
				unavailable = true;
				Console.WriteLine("[mobile] input devices: not known (" + e.GetType().Name + ")");
				Apply(false);
				return;
			}
			string[] fields = text.Split('|');
			int bits = fields.Length > 0 && int.TryParse(fields[0], out int b) ? b : 0;
			bool mouseNow = (bits & 1) != 0, keyboardNow = (bits & 2) != 0;
			devices = fields.Length > 1 ? fields[1] : "";
			if (fields.Length > 2 && fields[2].Length > 0)
			{
				Used(fields[2], ref mouseNow, ref keyboardNow);
			}
			// A Bluetooth mouse or keyboard asleep is gone from the list until it is touched again: the ways stay until a
			// finger shows that the player has gone over to the screen.
			bool finger = fingerTouched;
			fingerTouched = false;
			if (finger) lastTouch = Clock;
			mouseConnected = mouseNow || (mouseConnected && !finger);
			keyboardConnected = keyboardNow || (keyboardConnected && !finger);
			Apply(true);
		}

		/// <summary>From Touch: a finger has come down on the screen.</summary>
		public static void FingerTouched()
		{
			lastTouch = Clock;
			if (!UsesLastInput)
			{
				fingerTouched = true;
			}
		}

		/// <summary>From an iOS hook that sees only a real mouse: no synthetic cursor from the touch layer comes here.</summary>
		public static void NoteMouse()
		{
			// A mouse brushing past a live gesture must not take it over; after the gesture the next move speaks up.
			if (!Touch.TouchInProgress)
			{
				lastMouse = Clock;
			}
		}

		/// <summary>From IOSWindow.HandleKey: the hardware keyboard, not the soft keyboard or the injected keys.</summary>
		public static void NoteKeyboard()
		{
			if (!Touch.TouchInProgress)
			{
				lastKeyboard = Clock;
			}
		}

		private static bool lastDevicesUnavailable;

		/// <summary>
		/// The activity's list of every mouse and keyboard ("id:m|k|mk:e|i:name;...") against the devices the GLFW shim saw
		/// used (the last mouse event's, the last letter or digit key's). A mouse the system does not call external counts
		/// once it was used: scrcpy's UHID keyboard and mouse (the virtual bus) and a tablet's keyboard on pogo pins are not
		/// external to Android, and the game stayed in touch mode with them (the user, 2026-10-26, mirroring the phone to try
		/// the mouse mode: "devices: none"); unused, a phone's own devices that look like a mouse leave the mode alone. A
		/// keyboard, external or not, counts once a letter or digit was typed on it: Bluetooth game pads, remotes and
		/// selfie buttons that call themselves keyboards do not take the key wheel and the soft keyboard away (the user:
		/// "测试者可能用的是蓝牙外设"). With an older APK (no glfwAndroidLastDevices) an external keyboard counts as before.
		/// </summary>
		private static void Used(string all, ref bool mouseNow, ref bool keyboardNow)
		{
			int mouseDevice = -1, keyDevice = -1;
			if (!lastDevicesUnavailable)
			{
				try
				{
					glfwAndroidLastDevices(out mouseDevice, out keyDevice);
				}
				catch (Exception)
				{
					lastDevicesUnavailable = true;
				}
			}
			if (lastDevicesUnavailable)
			{
				return;
			}
			keyboardNow = false;
			foreach (string entry in all.Split(';'))
			{
				string[] parts = entry.Split(new[] { ':' }, 4);
				if (parts.Length < 4 || !int.TryParse(parts[0], out int id))
				{
					continue;
				}
				bool external = parts[2] == "e";
				bool mouse = !external && id == mouseDevice && parts[1].Contains("m"), keyboard = id == keyDevice && parts[1].Contains("k");
				mouseNow |= mouse;
				keyboardNow |= keyboard;
				if (mouse || (keyboard && !external))
				{
					devices += (devices.Length > 0 ? ", " : "") + parts[3] + (mouse && keyboard ? " (mouse, keyboard)" : mouse ? " (mouse)" : " (keyboard)");
				}
			}
		}

		/// <summary>After the devices or the choice changed: the parts that hold a state of their own are told.</summary>
		private static void Apply(bool tell)
		{
			bool mouse = Mouse, keyboard = Keyboard;
			if (announced && mouse == lastAppliedMouse && keyboard == lastAppliedKeyboard)
			{
				return;
			}
			bool first = !announced;
			announced = true;
			bool wasMouse = lastAppliedMouse;
			string source = Source();
			lastAppliedMouse = mouse;
			lastAppliedKeyboard = keyboard;
			Console.WriteLine("[mobile] input: " + (mouse ? "the game's mouse handling" : "touch") + ", " + (keyboard ? "the game's keyboard handling" : "touch keyboard") + " (" + setting + "; " + source + ")");
			Interface.KeyboardModeChanged(keyboard);
			if (tell && !first && setting == Auto && mouse != wasMouse)
			{
				Tell(mouse);
			}
		}

		private static string Source()
		{
			if (UsesLastInput)
			{
				if (lastTouch >= lastMouse && lastTouch >= lastKeyboard) return "last input: touch";
				if (lastMouse >= lastKeyboard) return "last input: mouse";
				return "last input: keyboard";
			}
			return devices.Length > 0 ? "devices: " + devices : "devices: none";
		}

		private static void Tell(bool mouse)
		{
			try
			{
				if (Current.ProgramState == ProgramState.Playing || Current.ProgramState == ProgramState.Entry)
				{
					Messages.Message(Texts.Chinese
						? (mouse ? "键鼠输入：改用电脑版的键鼠操作（设置 → 界面 →“操作方式”可以改）" : "触屏输入：改回触屏操作")
						: (mouse ? "Mouse input: the PC's mouse and keyboard handling (Options → Interface, \"Input\")" : "Touch input: touch handling again"), MessageTypeDefOf.SilentInput, false);
				}
			}
			catch (Exception e)
			{
				Console.WriteLine("[mobile] input: no message: " + e.Message);
			}
		}

		private static string Name(string value)
		{
			switch (value)
			{
				case TouchOnly: return Texts.Chinese ? "触屏" : "Touch";
				case MouseAndKeys: return Texts.Chinese ? "键鼠" : "Mouse and keyboard";
				default: return Texts.Chinese ? "自动" : "Automatic";
			}
		}

		private static string Now()
		{
			bool mouse = Mouse, keyboard = Keyboard;
			if (Texts.Chinese)
			{
				return mouse && keyboard ? "键鼠" : mouse ? "鼠标" : keyboard ? "键盘" : "触屏";
			}
			return mouse && keyboard ? "mouse and keyboard" : mouse ? "mouse" : keyboard ? "keyboard" : "touch";
		}

		/// <summary>The row on the interface page of the options (before the key wheel's).</summary>
		public static void OptionRow(Listing_Standard listing)
		{
			string shown = setting == Auto ? Name(Auto) + (Texts.Chinese ? "（现在：" + Now() + "）" : " (now: " + Now() + ")") : Name(setting);
			if (listing.ButtonTextLabeledPct(Texts.Chinese ? "操作方式" : "Input", shown, 0.6f, TextAnchor.MiddleLeft, null, Texts.Chinese
				? "自动：按最近一次真实输入切换。手指碰屏幕回到触屏操作；鼠标或触控板操作用电脑版的鼠标处理（悬停提示、点击直接放置、菜单行距同电脑版、不显示屏幕左右键）；硬件键盘操作用电脑版的键盘处理（不强制软键盘、隐藏自定义键盘）。手指照样可以点、拖地图、双指缩放。\n触屏：始终按触屏操作。\n键鼠：始终按键鼠操作。" + (devices.Length > 0 ? "\n\n现在接着的：" + devices : "")
				: "Automatic: the latest real input wins. A finger returns to touch handling; a mouse or trackpad uses the PC's mouse handling (tooltips, direct placement, PC menu spacing, no on-screen mouse buttons); a hardware key uses the PC's keyboard handling (no forced soft keyboard, no custom keyboard). Fingers still tap, drag the map and pinch.\nTouch: always touch.\nMouse and keyboard: always the PC's." + (devices.Length > 0 ? "\n\nConnected now: " + devices : "")))
			{
				var choices = new List<FloatMenuOption>();
				foreach (string value in new[] { Auto, TouchOnly, MouseAndKeys })
				{
					string chosen = value;
					choices.Add(new FloatMenuOption(Name(chosen), delegate
					{
						setting = chosen;
						Settings.Set("inputMode", chosen);
						Apply(false);
					}));
				}
				Find.WindowStack.Add(new FloatMenu(choices));
			}
		}
	}
}
