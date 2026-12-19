using System;
using System.Reflection;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace PortMobile
{
	/// <summary>
	/// The game moves the camera while the mouse rests at an edge of the screen (the option "屏幕边缘滚动", on by
	/// default): within 20 units of the top, the left or the right outside the corners, or 6 of the bottom. On a touch
	/// screen the engine's mouse stays where the last finger was, so a tap there kept the camera going until the next
	/// touch (testers, 2026-10-22: the save dialog's close button is at the top of the screen, and after it the map ran
	/// off upwards). While the mouse is where a finger put it (Touch.PointerFromFinger), the map's and the world's camera
	/// take it as over a window, which is what turns the edges off; a real mouse still scrolls at them.
	/// A selection box being dragged is the exception: the finger at the screen's edge scrolls the map as a mouse's drag
	/// does, so that the box can reach beyond the screen. The option counts as on while that drag lasts (it is off for
	/// many a player, which a finger resting at an edge would otherwise need it to be).
	/// </summary>
	internal static class EdgeScroll
	{
		public static void Start(Harmony harmony)
		{
			var before = new HarmonyMethod(typeof(EdgeScroll), nameof(BeforeDolly));
			var after = new HarmonyMethod(typeof(EdgeScroll), nameof(AfterDolly));
			harmony.Patch(AccessTools.Method(typeof(CameraDriver), "CalculateCurInputDollyVect"), prefix: before, postfix: after);
			harmony.Patch(AccessTools.Method(typeof(WorldCameraDriver), "CalculateCurInputDollyVect"), prefix: before, postfix: after);
			try
			{
				MethodInfo edgeOption = AccessTools.PropertyGetter(typeof(Prefs), nameof(Prefs.EdgeScreenScroll));
				harmony.Patch(edgeOption, prefix: new HarmonyMethod(typeof(EdgeScroll), nameof(BeforeEdgeOption)));
				Console.WriteLine("[mobile] a selection box dragged to the screen's edge scrolls the map (whatever the edge option says)");
			}
			catch (Exception e)
			{
				Console.WriteLine("[mobile] a selection box dragged to the screen's edge does not scroll the map: Prefs.EdgeScreenScroll is not as expected (" + e.Message + ")");
			}
		}

		/// <summary>Prefix of Prefs.EdgeScreenScroll's getter: on while a selection box is dragged.</summary>
		private static bool told;

		public static bool BeforeEdgeOption(ref bool __result)
		{
			if (Touch.BoxDragging)
			{
				__result = true;
				if (Touch.Verbose && !told)
				{
					told = true;
					Console.WriteLine("[mobile] the box's drag may scroll the map at the screen's edge (the edge option counts as on)");
				}
				return false;
			}
			told = false;
			return true;
		}

		/// <summary>Prefix of CalculateCurInputDollyVect (the map's and the world's camera): a finger's mouse is not at an edge, but a dragged box's is.</summary>
		public static void BeforeDolly(ref bool ___mouseCoveredByUI, out bool __state)
		{
			__state = ___mouseCoveredByUI;
			if (Touch.PointerFromFinger && !Touch.BoxDragging)
			{
				___mouseCoveredByUI = true;
			}
		}

		/// <summary>Postfix: the camera's own idea of it comes back.</summary>
		public static void AfterDolly(ref bool ___mouseCoveredByUI, bool __state)
		{
			___mouseCoveredByUI = __state;
		}
	}
}
