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
			if (s_harmony == null && percent >= 60f)
			{
				// DV Signals nicht vorhanden – nicht weiter lauschen
				try { WorldStreamingInit.LoadingStatusChanged -= OnLoadingStatus; } catch { }
				s_waiting = false;
				return;
			}
			if (percent >= 90f && (s_skipped > 0 || s_failed > 0))
			{
				Main.Log($"DV Signals: {s_skipped} Weiche(n) ohne Signale (entfernt oder Ausgang/Anfang frei){(s_failed > 0 ? $", {s_failed} Fehler abgefangen" : "")}.");
				s_skipped = s_failed = 0;
			}
		}

		private const string ManagerType = "Signals.Game.SignalManager";
		private static bool s_preBuilt;

		/// <summary>True, wenn DV Signals erkannt und gepatcht ist.</summary>
		public static bool Active => s_harmony != null;

		/// <summary>
		/// Prefix auf SignalManager.CheckStartCreation: DV Signals erzeugt seine Signale einmal bei 60 % des Ladens
		/// aus dem GANZEN Gleisnetz. Damit umgewandelte/neue Gleise und eigene Weichen genauso Signale bekommen wie
		/// die Originale, baut TrackPlacer sein Netz (inkl. Entfernen der ersetzten Originale) vorher fertig.
		/// Sonst entstehen die Signale auf den Originalgleisen, die TrackPlacer danach entfernt – und sind weg.
		/// </summary>
		private static void BeforeSignals(float percent)
		{
			if (percent < 60f) { s_preBuilt = false; return; }
			if (s_preBuilt) return;
			s_preBuilt = true;
			try
			{
				if (LoadOrder.Tracks) return; // schon gebaut (z. B. früher Aufbau vor den Wagen)
				Main.Log("DV Signals: eigenes Gleisnetz wird vor der Signal-Erzeugung gebaut.");
				TrackBuilder.EarlyBuild();
			}
			catch (Exception e) { Main.Log("DV Signals: Aufbau vor den Signalen fehlgeschlagen: " + e.Message); }
		}

		private static void AfterSignals() => SignalEditor.ApplyAll();

		private static Type? FindTypeByName(string fullName)
		{
			foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
			{
				Type? t;
				try { t = asm.GetType(fullName, false); } catch { continue; }
				if (t != null) return t;
			}
			return null;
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
				// Netz vor der Signal-Erzeugung fertig bauen
				var mgr = FindTypeByName(ManagerType);
				var check = mgr?.GetMethod("CheckStartCreation", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
				if (check != null)
					h.Patch(check, prefix: new HarmonyMethod(typeof(SignalsCompat).GetMethod(nameof(BeforeSignals), sf)));
				else Main.Log("DV Signals: CheckStartCreation nicht gefunden (neue Version?) – Gleise werden erst nach den Signalen gebaut.");
				// Eigene Signal-Änderungen nach jeder Signal-Erzeugung anwenden
				var create = mgr?.GetMethod("CreateSignals", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
				if (create != null)
					h.Patch(create, postfix: new HarmonyMethod(typeof(SignalsCompat).GetMethod(nameof(AfterSignals), sf)));
				else Main.Log("DV Signals: CreateSignals nicht gefunden (neue Version?) – eigene Signale werden nicht angewendet.");
				// Sicherheitsnetz: Update-Coroutine nach einem Fehler neu starten (sonst stehen alle Signale bis zum Neustart)
				var routine = mgr != null ? FindNested(mgr, "UpdateRoutine") : null;
				var moveNext = routine?.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
				if (moveNext != null)
					h.Patch(moveNext, finalizer: new HarmonyMethod(typeof(SignalsCompat).GetMethod(nameof(UpdateFinalizer), sf)));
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

		private static Type? FindNested(Type t, string part)
		{
			foreach (var n in t.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
				if (n.Name.Contains(part)) return n;
			return null;
		}

		private static float s_lastRestart = -100f;
		private static int s_restarts;

		/// <summary>
		/// Finalizer auf die Update-Coroutine von DV Signals. Sie fängt selbst keine Fehler ab – eine einzige Ausnahme
		/// (z. B. durch eine fremde Mod oder ein entferntes Signal) beendet sie, und kein Signal schaltet mehr.
		/// Wir loggen den Fehler und starten die Coroutine nach 1–5 s neu (höchstens alle 5 s).
		/// </summary>
		private static Exception? UpdateFinalizer(Exception? __exception, object __instance)
		{
			if (__exception == null) return null;
			try
			{
				if (++s_restarts <= 5) Main.Log("DV Signals: Fehler in der Signal-Aktualisierung abgefangen, Neustart: " + __exception);
				float now = UnityEngine.Time.realtimeSinceStartup;
				float delay = Math.Max(1f, 5f - (now - s_lastRestart)); // höchstens alle 5 s
				s_lastRestart = now + delay;
				var self = __instance.GetType().GetField("<>4__this", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(__instance) as UnityEngine.MonoBehaviour;
				if (self != null) self.StartCoroutine(RestartLater(self, delay));
			}
			catch (Exception e) { Main.Log("DV Signals: Neustart der Aktualisierung fehlgeschlagen: " + e.Message); }
			return null;
		}

		private static System.Collections.IEnumerator RestartLater(UnityEngine.MonoBehaviour manager, float delay)
		{
			yield return new UnityEngine.WaitForSecondsRealtime(delay);
			if (manager == null) yield break;
			var m = manager.GetType().GetMethod("UpdateRoutine", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
			if (m?.Invoke(manager, null) is not System.Collections.IEnumerator routine) yield break;
			var coro = manager.StartCoroutine(routine);
			manager.GetType().GetField("_updateCoro", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(manager, coro);
			Main.Log("DV Signals: Signal-Aktualisierung neu gestartet.");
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
