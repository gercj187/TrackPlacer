using System;
using System.Reflection;
using HarmonyLib;

namespace TrackPlacer.World
{
	/// <summary>
	/// Verträglichkeit mit der Mod „DV Signals“ (WhistleWiz/dv-signals, weiche Abhängigkeit, nur per Reflection).
	///
	/// DV Signals erzeugt beim Laden (ab 60 %) für JEDE Weiche in RailTrackRegistry.Junctions eine Signalgruppe und
	/// geht dabei ungeprüft davon aus, dass hinter jedem Weichenausgang ein weiteres Gleis hängt
	/// (SignalPlacer.BranchSignalDistance: branch.track.outBranch.track.GetKinkedPointSet()). Bei uns gibt es aber
	///  • entfernte (ausgeblendete) Spielweichen – ihre Gleise sind gelöst,
	///  • eigene Weichen mit freiem Ausgang oder freiem Anfang.
	/// → NullReferenceException, die Generierung bricht ab und das Spiel lädt nicht zu Ende.
	///
	/// Ein gezielter Prefix auf RealisticSignalPlacer.CreateGroup überspringt solche Weichen (keine Signalgruppe),
	/// ein Finalizer fängt jeden weiteren Fehler pro Weiche ab, statt das Laden scheitern zu lassen.
	/// Kein PatchAll; der Typ wird ohne AccessTools gesucht (kein Log-Spam, wenn DV Signals fehlt).
	/// Auf allen Rechnern identisch (nur abhängig von den Weichen) – die Signal-IDs im Multiplayer bleiben gleich,
	/// solange alle dieselbe Szene haben.
	/// </summary>
	internal static class SignalsCompat
	{
		private const string PlacerType = "Signals.Game.Generation.RealisticSignalPlacer";
		private static Harmony? s_harmony;
		private static bool s_waiting;
		private static int s_skipped, s_failed;

		/// <summary>Beim Laden der Mod aufrufen. Ist DV Signals noch nicht geladen, wird beim Ladebildschirm erneut versucht.</summary>
		public static void Apply()
		{
			if (s_harmony != null) return;
			if (TryPatch()) return;
			if (s_waiting) return;
			s_waiting = true;
			try { WorldStreamingInit.LoadingStatusChanged += OnLoadingStatus; } catch { }
		}

		private static void OnLoadingStatus(string msg, bool isError, float percent)
		{
			if (s_harmony == null && percent < 60f) TryPatch(); // vor der Signal-Erzeugung (60 %)
			if (s_harmony != null || percent >= 60f)
			{
				try { WorldStreamingInit.LoadingStatusChanged -= OnLoadingStatus; } catch { }
				s_waiting = false;
			}
			if (percent >= 90f && (s_skipped > 0 || s_failed > 0))
			{
				Main.Log($"DV Signals: {s_skipped} Weiche(n) ohne Signale (entfernt oder Ausgang/Anfang frei){(s_failed > 0 ? $", {s_failed} Fehler abgefangen" : "")}.");
				s_skipped = s_failed = 0;
			}
		}

		private static Type? FindType()
		{
			foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
			{
				Type? t;
				try { t = asm.GetType(PlacerType, false); } catch { continue; }
				if (t != null) return t;
			}
			return null;
		}

		private static bool TryPatch()
		{
			try
			{
				var type = FindType();
				if (type == null) return false;
				var original = type.GetMethod("CreateGroup", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
				if (original == null) { Main.Log("DV Signals gefunden, aber CreateGroup fehlt (neue Version?) – Verträglichkeits-Patch nicht aktiv."); return true; }
				var h = new Harmony("TrackPlacer.SignalsCompat");
				const BindingFlags sf = BindingFlags.Static | BindingFlags.NonPublic;
				h.Patch(original,
					prefix: new HarmonyMethod(typeof(SignalsCompat).GetMethod(nameof(Prefix), sf)),
					finalizer: new HarmonyMethod(typeof(SignalsCompat).GetMethod(nameof(Finalizer), sf)));
				s_harmony = h;
				Main.Log("DV Signals erkannt – Weichen mit freien Enden und entfernte Spielweichen werden bei der Signal-Erzeugung übersprungen.");
				// OnLoadingStatus meldet am Ende die Zahl übersprungener Weichen
				if (!s_waiting) { s_waiting = true; try { WorldStreamingInit.LoadingStatusChanged += OnLoadingStatus; } catch { } }
				return true;
			}
			catch (Exception e)
			{
				Main.Log("DV-Signals-Patch fehlgeschlagen: " + e.Message);
				return true; // nicht endlos wiederholen
			}
		}

		/// <summary>Weiche vollständig verbunden? Sonst keine Signalgruppe (Rückgabe null wie bei „keine Signale nötig“).</summary>
		private static bool Prefix(Junction junction, ref object? __result)
		{
			if (Usable(junction)) return true;
			s_skipped++;
			__result = null;
			return false;
		}

		private static Exception? Finalizer(Exception? __exception, ref object? __result)
		{
			if (__exception == null) return null;
			s_failed++;
			if (s_failed <= 3) Main.Log("DV Signals: Fehler bei einer Weiche abgefangen: " + __exception.GetType().Name + ": " + __exception.Message);
			__result = null;
			return null; // Fehler schlucken – die übrigen Weichen bekommen weiter Signale
		}

		private static bool Usable(Junction? j)
		{
			if (j == null || !j.gameObject.activeInHierarchy) return false; // entfernte Spielweiche (ausgeblendet)
			if (j.inBranch?.track == null) return false;                   // Weichenanfang frei
			if (j.outBranches == null || j.outBranches.Count == 0) return false;
			foreach (var b in j.outBranches)
			{
				var t = b?.track;
				if (t == null || VanillaRemover.IsRemoved(t)) return false;
				if (t.outBranch?.track == null) return false;               // Weichenausgang frei
				if (VanillaRemover.IsRemoved(t.outBranch.track)) return false;
			}
			return true;
		}
	}
}
