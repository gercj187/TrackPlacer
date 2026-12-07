using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DV.PointSet;
using TrackPlacer.Data;
using UnityEngine;
#if DVSIGNALS
using Signals.Game;
using Signals.Game.Controllers;
using Signals.Game.Generation;
using Signals.Game.Railway;
using Signals.Game.Aspects;
using GSignal = Signals.Game.Signal; // „Signal“ allein ist mehrdeutig (gleichnamiger Typ im Spiel)
#endif

namespace TrackPlacer.World
{
	/// <summary>Ein Signal von DV Signals unter dem Laser (automatisch erzeugt oder eigenes).</summary>
	internal sealed class SignalHandle
	{
		public object controller = null!;
		public GameObject? go;
		public Vector3 position;         // statisch
		public string type = "";         // Mainline, Entry … Distant, Repeater
		public bool old;
		public bool opposite;
		public bool canRebuild;          // Platzierung bekannt → Typ/Seite änderbar
		public PlacedSignalEdit? own;    // eigenes Signal (aus dem Layout)
		public float offset;             // seitlicher Versatz (+ = weiter weg vom Gleis)
		public float height;             // Höhenversatz
		public bool hideBase;            // Sockel ausgeblendet
	}

	/// <summary>
	/// Eigene Signale für die Mod „DV Signals“ (weiche Abhängigkeit): Die Automatik von DV Signals bleibt, TrackPlacer
	/// entfernt danach einzelne automatische Signale und setzt eigene (alle Signalarten des Packs). Die Änderungen stehen
	/// im Layout (signalEdits) und werden nach jeder Signal-Erzeugung von DV Signals in fester Reihenfolge angewendet –
	/// auf allen Rechnern gleich, damit die Signal-IDs im Multiplayer übereinstimmen.
	///
	/// Alles, was Typen aus DV Signals berührt, steckt in <see cref="SignalBridge"/> und wird nur über eigene,
	/// nicht inline-fähige Methoden erreicht – ohne installiertes DV Signals wird es nie kompiliert/aufgerufen.
	/// </summary>
	internal static class SignalEditor
	{
		/// <summary>Wählbare Signalarten (Reihenfolge = Mausrad-Reihenfolge).</summary>
		public static readonly string[] Types =
		{
			"Mainline", "Entry", "Exit", "ExitPax", "ExitMainline", "Diverging", "JunctionLeft", "JunctionRight",
			"Shunting", "ShuntingMajor", "ShuntingJunction", "Distant", "Repeater", "Turntable",
		};

		public static string TypeLabel(string t) => t switch
		{
			"Mainline" => Tr.T("Streckensignal", "Mainline signal"),
			"Entry" => Tr.T("Einfahrsignal", "Entry signal"),
			"Exit" => Tr.T("Ausfahrsignal", "Exit signal"),
			"ExitPax" => Tr.T("Ausfahrsignal Personenzug", "Passenger exit signal"),
			"ExitMainline" => Tr.T("Ausfahrsignal Strecke", "Mainline exit signal"),
			"Diverging" => Tr.T("Abzweigsignal", "Diverging signal"),
			"JunctionLeft" => Tr.T("Weichensignal links", "Junction signal left"),
			"JunctionRight" => Tr.T("Weichensignal rechts", "Junction signal right"),
			"Shunting" => Tr.T("Rangiersignal", "Shunting signal"),
			"ShuntingMajor" => Tr.T("Rangiersignal (groß)", "Major shunting signal"),
			"ShuntingJunction" => Tr.T("Rangiersignal Weiche", "Junction shunting signal"),
			"Distant" => Tr.T("Vorsignal", "Distant signal"),
			"Repeater" => Tr.T("Wiederholer", "Repeater"),
			"Turntable" => Tr.T("Drehscheibensignal", "Turntable signal"),
			_ => t,
		};

		/// <summary>DV Signals erkannt und Signale erzeugt?</summary>
		public static bool Available => SignalsCompat.Active && RunningCore();

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static bool RunningCore()
		{
#if DVSIGNALS
			try { return SignalBridge.Running; } catch { return false; }
#else
			return false;
#endif
		}

		/// <summary>Grund, warum es nicht geht (für das Funkgerät).</summary>
		public static string WhyNot =>
#if DVSIGNALS
			!SignalsCompat.Active ? Tr.T("DV Signals ist nicht installiert/aktiv", "DV Signals is not installed/active")
			: Tr.T("DV Signals hat noch keine Signale erzeugt", "DV Signals has not created signals yet");
#else
			Tr.T("Diese TrackPlacer-Version wurde ohne DV Signals gebaut", "This TrackPlacer build has no DV Signals support");
#endif

		/// <summary>Nach jeder Signal-Erzeugung von DV Signals (Postfix) – alle gespeicherten Änderungen anwenden.</summary>
		public static void ApplyAll()
		{
			if (!SignalsCompat.Active) return;
			try { ApplyAllCore(); }
			catch (Exception e) { Main.Log("Eigene Signale: Anwenden fehlgeschlagen: " + e); }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void ApplyAllCore()
		{
#if DVSIGNALS
			SignalBridge.ApplyAll();
#endif
		}

		public static SignalHandle? FindAt(Ray worldRay)
		{
			if (!Available) return null;
			try { return FindAtCore(worldRay); } catch (Exception e) { Main.Log("Signal suchen: " + e.Message); return null; }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static SignalHandle? FindAtCore(Ray worldRay)
		{
#if DVSIGNALS
			return SignalBridge.FindAt(worldRay);
#else
			return null;
#endif
		}

		/// <summary>Neues Signal am Laserpunkt auf dem Gleis. Vorderseite zeigt zum Spieler (flip dreht).</summary>
		public static bool Place(RailTrack track, Vector3 staticHit, Vector3 cameraForward, string type, bool old, bool flip, bool opposite, float offset, float height, out string error)
		{
			error = "";
			if (!Available) { error = WhyNot; return false; }
			try { return PlaceCore(track, staticHit, cameraForward, type, old, flip, opposite, offset, height, out error); }
			catch (Exception e) { error = e.Message; Main.Log("Signal setzen: " + e); return false; }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static bool PlaceCore(RailTrack track, Vector3 staticHit, Vector3 cameraForward, string type, bool old, bool flip, bool opposite, float offset, float height, out string error)
		{
#if DVSIGNALS
			return SignalBridge.Place(track, staticHit, cameraForward, type, old, flip, opposite, offset, height, out error);
#else
			error = WhyNot; return false;
#endif
		}

		/// <summary>Drehscheibensignal am näheren Ende der Drehscheibe unter dem Laser (dreht mit der Bühne mit).</summary>
		public static bool PlaceTurntable(Vector3 staticHit, bool old, bool opposite, float offset, float height, out string error)
		{
			error = "";
			if (!Available) { error = WhyNot; return false; }
			try { return PlaceTurntableCore(staticHit, old, opposite, offset, height, out error); }
			catch (Exception e) { error = e.Message; Main.Log("Drehscheibensignal setzen: " + e); return false; }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static bool PlaceTurntableCore(Vector3 staticHit, bool old, bool opposite, float offset, float height, out string error)
		{
#if DVSIGNALS
			return SignalBridge.PlaceTurntable(staticHit, old, opposite, offset, height, out error);
#else
			error = WhyNot; return false;
#endif
		}

		/// <summary>Beliebiges Signal (z. B. Rangiersignal) am näheren Bühnenende einrasten – dreht mit der Bühne mit.</summary>
		public static bool PlaceOnTurntable(Vector3 staticHit, Vector3 cameraForward, string type, bool old, bool flip, bool opposite, float offset, float height, out string error)
		{
			error = "";
			if (!Available) { error = WhyNot; return false; }
			try { return PlaceOnTurntableCore(staticHit, cameraForward, type, old, flip, opposite, offset, height, out error); }
			catch (Exception e) { error = e.Message; Main.Log("Signal auf Drehscheibe setzen: " + e); return false; }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static bool PlaceOnTurntableCore(Vector3 staticHit, Vector3 cameraForward, string type, bool old, bool flip, bool opposite, float offset, float height, out string error)
		{
#if DVSIGNALS
			return SignalBridge.PlaceOnTurntable(staticHit, cameraForward, type, old, flip, opposite, offset, height, out error);
#else
			error = WhyNot; return false;
#endif
		}

		/// <summary>Punkt auf einer Drehscheiben-Bühne (statisch) unter/nahe dem Laser, sonst null – für Vorschau und Einrasten.</summary>
		public static Vector3? TurntablePointNear(Vector3 staticHit)
		{
			if (!Available) return null;
			try { return TurntablePointCore(staticHit); } catch { return null; }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static Vector3? TurntablePointCore(Vector3 staticHit)
		{
#if DVSIGNALS
			return SignalBridge.TurntablePoint(staticHit, out _, out _);
#else
			return null;
#endif
		}

		/// <summary>Ende einer Drehscheibe nahe am Punkt (statisch) – für die Laser-Vorschau.</summary>
		public static Vector3? TurntableEndNear(Vector3 staticHit)
		{
			if (!Available) return null;
			try { return TurntableEndCore(staticHit); } catch { return null; }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static Vector3? TurntableEndCore(Vector3 staticHit)
		{
#if DVSIGNALS
			return SignalBridge.TurntableEndNear(staticHit, out _, out _);
#else
			return null;
#endif
		}

		/// <summary>Lässt sich das Signal an seiner Stelle in diese Art umbauen? (Vorsignale brauchen ein Hauptsignal voraus)</summary>
		public static bool CanBuild(SignalHandle h, string type)
		{
			if (!Available) return false;
			try { return CanBuildCore(h, type); } catch { return true; }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static bool CanBuildCore(SignalHandle h, string type)
		{
#if DVSIGNALS
			return SignalBridge.CanBuild(h, type);
#else
			return false;
#endif
		}

		/// <summary>Live-Vorschau beim Verschieben: Signalmodell um Versatz/Höhe bewegen (ohne Speichern).</summary>
		public static void PreviewMove(SignalHandle h, float dOffset, float dHeight)
		{
			if (!Available) return;
			try { PreviewCore(h, dOffset, dHeight); } catch { }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void PreviewCore(SignalHandle h, float dOffset, float dHeight)
		{
#if DVSIGNALS
			SignalBridge.PreviewMove(h, dOffset, dHeight);
#endif
		}

		public static bool Remove(SignalHandle h, out string error)
		{
			error = "";
			if (!Available) { error = WhyNot; return false; }
			try { return RemoveCore(h, out error); }
			catch (Exception e) { error = e.Message; Main.Log("Signal entfernen: " + e); return false; }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static bool RemoveCore(SignalHandle h, out string error)
		{
#if DVSIGNALS
			return SignalBridge.Remove(h, out error);
#else
			error = WhyNot; return false;
#endif
		}

		/// <summary>Signal an gleicher Stelle neu aufbauen: andere Art, andere Seite, alte/neue Bauart.</summary>
		public static SignalHandle? Rebuild(SignalHandle h, string type, bool old, bool opposite, float offset, float height, out string error, bool? hideBase = null)
		{
			error = "";
			if (!Available) { error = WhyNot; return null; }
			try { return RebuildCore(h, type, old, opposite, offset, height, out error, hideBase); }
			catch (Exception e) { error = e.Message; Main.Log("Signal ändern: " + e); return null; }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static SignalHandle? RebuildCore(SignalHandle h, string type, bool old, bool opposite, float offset, float height, out string error, bool? hideBase)
		{
#if DVSIGNALS
			return SignalBridge.Rebuild(h, type, old, opposite, offset, height, out error, hideBase);
#else
			error = WhyNot; return null;
#endif
		}

		/// <summary>Alle eigenen Signal-Änderungen verwerfen (Automatik gilt wieder ab dem nächsten Laden).</summary>
		public static int ClearAll()
		{
			int n = LayoutStore.Layout.signalEdits.Count;
			LayoutStore.Layout.signalEdits.Clear();
			LayoutStore.SaveQuiet();
			return n;
		}

		public static void OnWorldUnloaded()
		{
			if (!SignalsCompat.Active) return;
			try { ResetCore(); } catch { }
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void ResetCore()
		{
#if DVSIGNALS
			SignalBridge.Reset();
#endif
		}

		// ---------- gemeinsame Hilfen (ohne DV-Signals-Typen) ----------

		/// <summary>Gleis zu einer gespeicherten Änderung: eigenes per ID, sonst das nächste Gleis am Punkt (Name bevorzugt).</summary>
		internal static RailTrack? ResolveTrack(PlacedSignalEdit e)
		{
			if (!string.IsNullOrEmpty(e.trackId) && TrackBuilder.Built.TryGetValue(e.trackId, out var own) && own != null) return own;
			Vector3 p = e.Position;
			RailTrack? best = null; float bestD = 9f; // max. 3 m
			foreach (var t in TrackBuilder.Built.Values)
			{
				if (t == null) continue;
				float d = NearestSqr(t, p, out _);
				if (d < bestD) { bestD = d; best = t; }
			}
			var v = VanillaRemover.FindNear(p, 3f);
			if (v != null)
			{
				float d = NearestSqr(v, p, out _);
				if (d < bestD || (best != null && v.name == e.trackName && d < bestD + 1f)) { best = v; }
			}
			return best;
		}

		/// <summary>
		/// Laserpunkt stufenlos auf das Gleis projizieren (zwischen den Stützpunkten interpoliert – die „geknickte“
		/// Punktliste hat auf Geraden nur wenige Punkte, daher rastete es bisher grob ein). Liefert Lage (statisch),
		/// Richtung, Strecke ab Gleisanfang und den nächsten Stützpunkt (für DV Signals).
		/// </summary>
		internal static bool ProjectOnTrack(RailTrack t, Vector3 staticPos, out Vector3 pos, out Vector3 forward, out double span, out int nearest)
		{
			pos = staticPos; forward = Vector3.forward; span = 0; nearest = -1;
			var pts = t.GetKinkedPointSet()?.points;
			if (pts == null || pts.Length == 0) return false;
			if (pts.Length == 1) { pos = (Vector3)pts[0].position; forward = pts[0].forward; span = pts[0].span; nearest = 0; return true; }
			float best = float.MaxValue;
			for (int i = 0; i < pts.Length - 1; i++)
			{
				Vector3 a = (Vector3)pts[i].position, b = (Vector3)pts[i + 1].position;
				Vector3 ab = b - a; ab.y = 0f;
				Vector3 ap = staticPos - a; ap.y = 0f;
				float len2 = ab.sqrMagnitude;
				float f = len2 < 1e-6f ? 0f : Mathf.Clamp01(Vector3.Dot(ap, ab) / len2);
				Vector3 q = Vector3.Lerp(a, b, f);
				float d = (q.x - staticPos.x) * (q.x - staticPos.x) + (q.z - staticPos.z) * (q.z - staticPos.z);
				if (d >= best) continue;
				best = d;
				pos = q;
				forward = Vector3.Lerp(pts[i].forward, pts[i + 1].forward, f).normalized;
				span = pts[i].span + (pts[i + 1].span - pts[i].span) * f;
				nearest = f < 0.5f ? i : i + 1;
			}
			return true;
		}

		/// <summary>Quadrat des waagerechten Abstands zum nächsten Punkt des Gleises und dessen Index.</summary>
		internal static float NearestSqr(RailTrack t, Vector3 staticPos, out int index)
		{
			index = -1;
			var pts = t.GetKinkedPointSet()?.points;
			if (pts == null || pts.Length == 0) return float.MaxValue;
			float best = float.MaxValue;
			for (int i = 0; i < pts.Length; i++)
			{
				Vector3 q = (Vector3)pts[i].position;
				float d = (q.x - staticPos.x) * (q.x - staticPos.x) + (q.z - staticPos.z) * (q.z - staticPos.z);
				if (d < best) { best = d; index = i; }
			}
			return best;
		}

		internal static string OwnIdOf(RailTrack t)
		{
			foreach (var kv in TrackBuilder.Built) if (kv.Value == t) return kv.Key;
			return "";
		}
	}

#if DVSIGNALS
	/// <summary>Direkter Zugriff auf DV Signals (nur kompiliert, wenn DV Signals beim Bauen gefunden wurde).</summary>
	internal static class SignalBridge
	{
		private static readonly Dictionary<string, BasicSignalController> s_own = new Dictionary<string, BasicSignalController>();

		public static bool Running => SignalManager.Running;
		private static List<BasicSignalController> All => SignalManager.Instance.AllControllers;

		public static void Reset() { s_own.Clear(); s_free.Clear(); }

		public static void ApplyAll()
		{
			s_own.Clear();
			s_identity.Clear();
			s_free.Clear();
			EnsureWalkerPatch();
			if (LayoutStore.Layout.signalEdits.Count > 0) FreezeNames();
			var edits = LayoutStore.Layout.signalEdits;
			if (edits.Count == 0) return;
			int removed = 0, added = 0, failed = 0;
			foreach (var e in edits.Where(x => x.kind == "remove").ToList())
				if (ApplyRemove(e)) removed++; else Main.Log($"Eigene Signale: zu entfernendes Signal bei {e.Position} nicht gefunden (Automatik geändert?)");
			foreach (var e in edits.Where(x => x.kind == "add").ToList())
				if (ApplyAdd(e, out string err)) added++; else { failed++; Main.Log($"Eigene Signale: Signal {e.id} ({e.type}) nicht gesetzt: {err}"); }
			// Vorsignale wirklich entfernter Signale (nicht ersetzt) jetzt löschen; ersetzte hängen am neuen Signal
			foreach (var i in s_identity.Values.Where(x => !x.used)) DestroyDistants(i);
			RefreshBlocks();
			Main.Log($"Eigene Signale: {removed} automatische entfernt, {added} eigene gesetzt{(failed > 0 ? $", {failed} fehlgeschlagen" : "")}.");
		}

		// ---------- Anwenden ----------

		private static Vector3 StaticPos(BasicSignalController c) => c.Position - GameAccess.OriginShift;

		/// <summary>
		/// Gleispunkte sind statisch, Instantiate braucht Weltkoordinaten. DV Signals erzeugt beim Laden (Verschiebung 0)
		/// und kann deshalb direkt die Gleispunkte nehmen – zur Laufzeit (Spieler weit vom Ursprung) landete ein neues
		/// oder geändertes Signal sonst um die Weltverschiebung versetzt irgendwo im Nichts.
		/// </summary>
		private static Vector3d WorldPos(Vector3d staticPos) => staticPos + new Vector3d(GameAccess.OriginShift);
		private static float Yaw(BasicSignalController c) => c.Definition != null ? c.Definition.transform.eulerAngles.y : 0f;

		private static bool ApplyRemove(PlacedSignalEdit e)
		{
			if (e.type == "Turntable")
			{
				// Drehscheibensignale drehen mit – nicht über die Position, sondern über Drehscheibe + Bühnenende finden
				TurntableSignalController? ts = null;
				if (!string.IsNullOrEmpty(e.trackName))
					ts = All.OfType<TurntableSignalController>().FirstOrDefault(x => x != null && x.Exists && !s_own.ContainsValue(x)
						&& x.Track != null && x.Track.uniqueID == e.trackName && (x.Direction == TrackDirection.Out) == e.dirOut);
				else
				{
					// ältere Einträge ohne Drehscheiben-ID: nächstes Drehscheibensignal (bis 25 m)
					float bd = 25f * 25f;
					foreach (var x in All.OfType<TurntableSignalController>())
					{
						if (x == null || !x.Exists || s_own.ContainsValue(x)) continue;
						float d = (StaticPos(x) - e.Position).sqrMagnitude;
						if (d < bd) { bd = d; ts = x; }
					}
				}
				if (ts == null) return false;
				s_identity[e.id] = Capture(ts);
				DestroyWithDistants(ts, keepDistants: true);
				return true;
			}
			BasicSignalController? best = null; float bestD = 2.25f; // 1,5 m
			foreach (var c in All)
			{
				if (c == null || !c.Exists || s_own.ContainsValue(c)) continue;
				float d = (StaticPos(c) - e.Position).sqrMagnitude;
				if (d >= bestD || Mathf.Abs(Mathf.DeltaAngle(Yaw(c), e.yaw)) > 45f) continue;
				bestD = d; best = c;
			}
			if (best == null) return false;
			s_identity[e.id] = Capture(best); // Nummer, Name und Vorsignale für das ersetzende eigene Signal merken
			DestroyWithDistants(best, keepDistants: true);
			return true;
		}

		// ---------- Nummer und Name eines ersetzten Signals übernehmen ----------
		// Ein geändertes Signal ist technisch ein neues Signal (neuer Controller) und bekäme sonst eine neue,
		// fortlaufende Nummer (z. B. 1534) und einen Ersatznamen (S1318) statt z. B. 302 / „D1“.

		private sealed class Identity
		{
			public int ctrlId;
			public string name = "";
			public int[] signals = new int[0];
			public int[] shunting = new int[0];
			public Vector3 pos;
			public bool used;
			public List<DistantSignalController> distants = new List<DistantSignalController>();
			// Platz in der Weichengruppe von DV Signals (nur darüber finden andere Signale dieses Signal)
			public Junction? junction;
			public int slot;          // 0 keiner, 1 Weichensignal, 2 Rückwärts-Weichensignal, 3 Abzweigsignal
			public int branchIndex;
			public RailTrack? startTrack;
			public TrackDirection startDir;
		}

		// ---------- Einbindung in die Signalsteuerung ----------
		// DV Signals findet das nächste Signal ausschließlich über die Weichengruppen (JunctionSignalGroup:
		// Weichensignal, Rückwärts-Weichensignal, Abzweigsignale). Ein neues Signal außerhalb einer Gruppe wird von
		// den anderen Signalen übersehen – Blöcke laufen durch, es ist „nicht eingebunden“. Deshalb:
		//  • ersetztes Signal → exakt denselben Platz in derselben Gruppe übernehmen
		//  • neues Signal vor einer spitz befahrenen Weiche → Weichensignal der Gruppe
		//  • neues Signal hinter einer Weiche Richtung Weiche → Abzweigsignal der Gruppe
		//  • sonst (freie Strecke) → eigene Liste + Postfix auf den TrackWalker von DV Signals, der Blöcke dort enden lässt

		private static readonly List<TrackSignalController> s_free = new List<TrackSignalController>();
		private static bool s_walkerPatched;
		private static readonly System.Reflection.FieldInfo? FGroups = typeof(SignalManager).GetField("_junctionSignals", Inst);
		private static readonly System.Reflection.MethodInfo? MSetGroup = typeof(BasicSignalController).GetProperty("Group", Inst)?.GetSetMethod(true);

		private static JunctionSignalGroup? GroupFor(Junction j)
		{
			var mgr = SignalManager.Instance;
			if (mgr.TryGetJunctionGroup(j, out var g) && g != null) return g;
			if (FGroups?.GetValue(mgr) is not Dictionary<Junction, JunctionSignalGroup> dict) return null;
			g = new JunctionSignalGroup(j);
			dict[j] = g;
			return g;
		}

		private static bool Put(JunctionSignalGroup g, BasicSignalController c, int slot, int index)
		{
			switch (slot)
			{
				case 1 when c is JunctionSignalController jc: g.JunctionSignal = jc; break;
				case 2 when c is TrackSignalController rc: g.ReverseJunctionSignal = rc; break;
				case 3 when c is TrackSignalController bc: g.BranchSignals.Insert(Mathf.Clamp(index, 0, g.BranchSignals.Count), bc); break;
				default: return false;
			}
			MSetGroup?.Invoke(c, new object[] { g });
			return true;
		}

		private static void Integrate(BasicSignalController c, Identity? id)
		{
			if (c is DistantSignalController) return;
			try
			{
				if (id != null && id.slot != 0 && id.junction != null && GroupFor(id.junction) is JunctionSignalGroup gi && Put(gi, c, id.slot, id.branchIndex)) return;
				if (c is JunctionSignalController jc && GroupFor(jc.Junction) is JunctionSignalGroup gj
					&& (gj.JunctionSignal == null || !gj.JunctionSignal.Exists) && Put(gj, c, 1, 0)) return;
				if (c is TrackSignalController tc && tc.StartingTrack != null && tc.StartingTrack.isJunctionTrack && tc.Direction == TrackDirection.In
					&& tc.StartingTrack.inJunction != null && GroupFor(tc.StartingTrack.inJunction) is JunctionSignalGroup gb
					&& !(gb.TryGetControllerForTrack(tc.StartingTrack, out var ex) && ex.Exists) && Put(gb, c, 3, gb.BranchSignals.Count)) return;
				if (c is TrackSignalController free) { s_free.Add(free); EnsureWalkerPatch(); }
			}
			catch (Exception e) { Main.Log($"Eigene Signale: Signal {c.Id} nicht eingebunden: {e.Message}"); }
		}

		private static void EnsureWalkerPatch()
		{
			if (s_walkerPatched) return;
			s_walkerPatched = true;
			try
			{
				var m = typeof(TrackWalker).GetMethod("GetTracksUntilSignal", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
				var post = typeof(SignalBridge).GetMethod(nameof(WalkerPostfix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
				if (m == null || post == null) { Main.Log("Eigene Signale: TrackWalker.GetTracksUntilSignal nicht gefunden (neue DV-Signals-Version?) – Signale auf freier Strecke werden nicht eingebunden."); return; }
				new HarmonyLib.Harmony("TrackPlacer.SignalsFree").Patch(m, postfix: new HarmonyLib.HarmonyMethod(post));
			}
			catch (Exception e) { Main.Log("Eigene Signale: TrackWalker-Patch fehlgeschlagen: " + e.Message); }
		}

		/// <summary>Block endet vor dem ersten Gleis, an dem ein eigenes Signal auf freier Strecke beginnt.</summary>
		private static void WalkerPostfix(BasicSignalController? ignore, Predicate<BasicSignalController> condition, ref TrackWalker.ControllerInfo info, ref List<TrackInfo> __result)
		{
			if (s_free.Count == 0 || __result == null) return;
			for (int i = 0; i < __result.Count; i++)
			{
				var t = __result[i];
				foreach (var f in s_free)
				{
					if (f == null || !f.Exists || f == ignore || f.StartingTrack != t.Track || f.Direction != t.Direction) continue;
					if (condition != null && !condition(f)) continue;
					__result.RemoveRange(i, __result.Count - i);
					if (info != null)
					{
						info.Signal = f;
						info.SignalDirection = t.Direction;
						info.IsDeadEnd = false;
						info.IsSelfLoop = false;
					}
					return;
				}
			}
		}

		private static void DestroyDistants(Identity i)
		{
			foreach (var d in i.distants)
				if (d != null && d.Exists) { ClearReservations(d); d.Destroy(); }
			i.distants.Clear();
		}

		private static readonly System.Reflection.PropertyInfo? PHome = typeof(DistantSignalController).GetProperty("Home", Inst);
		private static readonly System.Reflection.MethodInfo? MUpdateFromHome = typeof(DistantSignalController).GetMethod("UpdateFromHome", Inst);

		/// <summary>
		/// Vorsignal an ein neues Hauptsignal hängen (statt es mit dem alten zu löschen): Home umsetzen, Aspekt-Ereignis
		/// umhängen, Block neu (Vorsignal → Hauptsignal), Namen neu ableiten (z. B. „D1“-Vorsignal) und sofort anzeigen.
		/// </summary>
		private static bool Rehome(DistantSignalController d, BasicSignalController home)
		{
			if (PHome == null || MUpdateFromHome == null) return false;
			try
			{
				var handler = (Action<GSignal, IAspect?>)Delegate.CreateDelegate(typeof(Action<GSignal, IAspect?>), d, MUpdateFromHome);
				var old = d.Home;
				if (old != null) old.AnyAspectChanged -= handler;
				PHome.SetValue(d, home);
				home.AnyAspectChanged += handler;
				foreach (var s in d.Signals) s.SetBlock(TrackBlock.CreateForDistant(home, d.Distance));
				FCtrlName?.SetValue(d, "");
				FNeedName?.SetValue(d, true); // Vorsignal-Namen neu vom neuen Hauptsignal ableiten
				foreach (var s in d.AllSignals) FSigName?.SetValue(s, null);
				d.Update(true, false);
				return true;
			}
			catch (Exception e) { Main.Log($"Eigene Signale: Vorsignal {d.Id} nicht umgehängt: {e.Message}"); return false; }
		}

		private static readonly Dictionary<string, Identity> s_identity = new Dictionary<string, Identity>();
		private const System.Reflection.BindingFlags Inst = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
		private static readonly System.Reflection.FieldInfo? FCtrlId = typeof(BasicSignalController).GetField("Id", Inst);
		private static readonly System.Reflection.FieldInfo? FCtrlName = typeof(BasicSignalController).GetField("_internalName", Inst);
		private static readonly System.Reflection.FieldInfo? FNeedName = typeof(BasicSignalController).GetField("_needName", Inst);
		private static readonly System.Reflection.FieldInfo? FSigId = typeof(GSignal).GetField("Id", Inst);
		private static readonly System.Reflection.FieldInfo? FSigName = typeof(GSignal).GetField("_internalName", Inst);
		private static readonly System.Reflection.FieldInfo? FIdToCtrl = typeof(SignalManager).GetField("_idToController", Inst);
		private static readonly System.Reflection.FieldInfo? FSigReg = typeof(SignalManager).GetField("_signalRegistry", Inst);

		private static Identity Capture(BasicSignalController c)
		{
			string name = "";
			try { name = c.InternalName; } catch { }
			var id = new Identity
			{
				ctrlId = c.Id,
				name = name,
				signals = c.Signals.Select(s => s.Id).ToArray(),
				shunting = c.ShuntingSignals.Select(s => s.Id).ToArray(),
				pos = StaticPos(c),
				distants = All.OfType<DistantSignalController>().Where(x => x != null && x.Home == c).ToList(),
			};
			var g = c.Group;
			if (g != null)
			{
				id.junction = g.Junction;
				if (g.JunctionSignal == c) id.slot = 1;
				else if (g.ReverseJunctionSignal == c) id.slot = 2;
				else if (c is TrackSignalController bt && g.BranchSignals.IndexOf(bt) is int bi && bi >= 0) { id.slot = 3; id.branchIndex = bi; }
			}
			if (c is TrackSignalController ts) { id.startTrack = ts.StartingTrack; id.startDir = ts.Direction; }
			return id;
		}

		/// <summary>Gemerkte Identität für eine add-Änderung: über „replaces“, sonst ein entferntes Signal ≤ 4 m daneben.</summary>
		private static Identity? FindIdentity(PlacedSignalEdit e)
		{
			if (!string.IsNullOrEmpty(e.replaces) && s_identity.TryGetValue(e.replaces, out var r) && !r.used) return r;
			Identity? best = null; float bestD = 16f; // 4 m (Mast steht seitlich neben dem Gleispunkt)
			foreach (var i in s_identity.Values)
			{
				if (i.used) continue;
				float d = (i.pos - e.Position).sqrMagnitude;
				if (d < bestD) { bestD = d; best = i; }
			}
			return best;
		}

		private static void ApplyIdentity(BasicSignalController c, Identity id)
		{
			id.used = true;
			try
			{
				var mgr = SignalManager.Instance;
				if (FCtrlId != null && FIdToCtrl?.GetValue(mgr) is Dictionary<int, BasicSignalController> ctrls
					&& c.Id != id.ctrlId && !ctrls.ContainsKey(id.ctrlId))
				{
					ctrls.Remove(c.Id);
					FCtrlId.SetValue(c, id.ctrlId);
					ctrls[id.ctrlId] = c;
				}
				if (FSigId != null && FSigReg?.GetValue(mgr) is Dictionary<int, GSignal> sigs)
				{
					Reassign(c.Signals, id.signals, sigs);
					Reassign(c.ShuntingSignals, id.shunting, sigs);
				}
				if (!string.IsNullOrEmpty(id.name))
				{
					FCtrlName?.SetValue(c, id.name);
					FNeedName?.SetValue(c, false); // sonst erzeugt DV Signals beim ersten Zugriff doch einen neuen Namen
					foreach (var s in c.AllSignals) FSigName?.SetValue(s, null); // Schirm-Namen neu ableiten (D1, D1-A …)
				}
				// Vorsignale des ersetzten Signals behalten und mit dem neuen verbinden
				foreach (var d in id.distants.ToList())
				{
					if (d == null || !d.Exists) continue;
					if (c is DistantSignalController || !Rehome(d, c)) { ClearReservations(d); d.Destroy(); }
				}
				id.distants.Clear();
			}
			catch (Exception e) { Main.Log("Eigene Signale: Nummer/Name nicht übernommen: " + e.Message); }
		}

		private static void Reassign(GSignal[] now, int[] old, Dictionary<int, GSignal> reg)
		{
			for (int i = 0; i < now.Length && i < old.Length; i++)
			{
				var s = now[i];
				if (s == null || s.Id == old[i] || reg.ContainsKey(old[i])) continue;
				reg.Remove(s.Id);
				FSigId!.SetValue(s, old[i]);
				reg[old[i]] = s;
			}
		}

		private static void DestroyWithDistants(BasicSignalController c, bool keepDistants = false)
		{
			if (!keepDistants)
				foreach (var d in All.OfType<DistantSignalController>().Where(x => x.Home == c).ToList()) { ClearReservations(d); d.Destroy(); }
			ClearReservations(c);
			c.Destroy();
		}

		/// <summary>
		/// Reservierungen eines Signals vor dem Zerstören aufheben. Sonst bleibt es im TrackReserver eingetragen und
		/// der nächste Reservierungs-Check (CheckShuntingReserveAnother) läuft in eine NullReferenceException.
		/// </summary>
		private static void ClearReservations(BasicSignalController c)
		{
			try { foreach (var s in c.AllSignals) if (s != null) TrackReserver.ClearFromSignal(s); }
			catch (Exception e) { Main.Log("Eigene Signale: Reservierung nicht aufgehoben: " + e.Message); }
		}

		private static bool ApplyAdd(PlacedSignalEdit e, out string error, Identity? ident = null)
		{
			error = "";
			if (e.type == "Turntable") return ApplyTurntable(e, ident, out error);
			if (e.turntable) return ApplyOnTurntable(e, ident, out error);
			var track = SignalEditor.ResolveTrack(e);
			if (track == null) { error = Tr.T("Gleis nicht gefunden", "Track not found"); return false; }
			var ps = track.GetKinkedPointSet();
			if (ps?.points == null || !SignalEditor.ProjectOnTrack(track, e.Position, out Vector3 ppos, out Vector3 pfwd, out double pspan, out int idx) || idx < 0)
			{ error = Tr.T("Gleis nicht lesbar", "Track not readable"); return false; }
			// e.dirOut = BLICKRICHTUNG des Signals (wie DV Signals: PlacementInfo.Direction zeigt den ankommenden Zügen
			// entgegen, das Modell wird in diese Richtung gedreht). Die Züge fahren entgegengesetzt darauf zu.
			var dir = e.dirOut ? TrackDirection.Out : TrackDirection.In;
			bool travelOut = !e.dirOut;
			var travelDir = travelOut ? TrackDirection.Out : TrackDirection.In;
			Vector3 facing = e.dirOut ? pfwd : -pfwd;
			Vector3 travel = -facing;
			var pack = SignalManager.CurrentPack;
			if (pack == null) { error = "Signal-Pack fehlt"; return false; }
			var info = new SignalPlacementInfo(track, dir, idx, pspan, e.opposite);
			ident ??= FindIdentity(e);

			BasicSignalController controller;
			if (e.type == "Distant" || e.type == "Repeater")
			{
				bool repeater = e.type == "Repeater";
				var def = repeater ? (pack.RepeaterSignal ?? pack.DistantSignal) : pack.DistantSignal;
				if (def == null) { error = Tr.T("Das Signal-Pack hat kein Vorsignal", "The signal pack has no distant signal"); return false; }
				var home = FindHome(ppos + GameAccess.OriginShift, travel, out float distance);
				if (home == null) { error = Tr.T("Kein Hauptsignal voraus (bis 2 km, gleiche Richtung)", "No main signal ahead (up to 2 km, same direction)"); return false; }
				var inst = SignalPlacer.InstantiateFromDef(def, new Vector3d(ppos + GameAccess.OriginShift), facing, e.opposite, track);
				Tweak(inst, facing, e);
				controller = new DistantSignalController(inst, home, info, distance, repeater);
			}
			else
			{
				if (!Enum.TryParse(e.type, out PrefabType pt)) pt = PrefabType.Mainline;
				var def = SignalPlacer.GetForType(pack, pt, e.old) ?? pack.Signal;
				if (def == null) { error = Tr.T("Signal-Pack ohne passendes Signal", "Signal pack has no matching signal"); return false; }
				var inst = SignalPlacer.InstantiateFromDef(def, new Vector3d(ppos + GameAccess.OriginShift), facing, e.opposite, track);
				Tweak(inst, facing, e);

				// Block beginnt dort, wohin der Zug nach dem Signal fährt: Weiche (spitz befahren) → Weichensignal,
				// Signal nahe am Gleisende → nächstes Gleis, sonst dieses Gleis.
				double total = ps.points[ps.points.Length - 1].span;
				double remaining = travelOut ? total - pspan : pspan;
				bool nearEnd = remaining < total * 0.5;
				Junction? jn = travelOut ? track.outJunction : track.inJunction;
				// nur spitz befahrene Weiche (Gleis hängt am Weichenanfang) – stumpf befahren gilt als normales Gleis
				if (ident != null && ident.slot == 1 && ident.junction != null)
					controller = new JunctionSignalController(inst, ident.junction, null, info); // wie das ersetzte Weichensignal
				else if (ident != null && (ident.slot == 2 || ident.slot == 3) && ident.startTrack != null)
					controller = new TrackSignalController(inst, ident.startTrack, ident.startDir, info); // wie das ersetzte Signal
				else if (jn != null && nearEnd && jn.inBranch?.track == track)
					controller = new JunctionSignalController(inst, jn, null, info);
				else
				{
					RailTrack start = track; var startDir = travelDir;
					var br = travelOut ? track.outBranch : track.inBranch;
					if (nearEnd && br?.track != null) { start = br.track; startDir = br.first ? TrackDirection.Out : TrackDirection.In; }
					controller = new TrackSignalController(inst, start, startDir, info);
				}
				controller.IsOld = e.old;
				controller.PrefabType = pt;
				controller.Type = pt switch
				{
					PrefabType.Entry => SignalType.Entry,
					PrefabType.Exit => SignalType.Exit,
					PrefabType.ExitPax => SignalType.ExitPax,
					PrefabType.ExitMainline => SignalType.ExitMainline,
					PrefabType.Shunting or PrefabType.ShuntingJunction or PrefabType.ShuntingMajor => SignalType.Shunting,
					_ => SignalType.Mainline,
				};
			}
			ShiftTrackside(controller);
			if (ident != null) ApplyIdentity(controller, ident);
			Integrate(controller, ident);
			if (!string.IsNullOrEmpty(e.name)) controller.NameOverride = e.name;
			if (e.hideBase) HideBase(controller);
			s_own[e.id] = controller;
			return true;
		}

		/// <summary>
		/// Streckenteile des Signals (z. B. Gleismagnet) setzt DV Signals im Konstruktor auf die statischen Gleispunkte –
		/// beim Laden stimmt das (Weltverschiebung 0), zur Laufzeit landen sie um die Verschiebung versetzt im Nichts.
		/// </summary>
		private static void ShiftTrackside(BasicSignalController c)
		{
			Vector3 shift = GameAccess.OriginShift;
			if (shift.sqrMagnitude < 1e-6f || c.Definition == null) return;
			foreach (var item in c.Definition.TracksideObjects)
				if (item != null) item.transform.position += shift;
		}

		/// <summary>Nächstes Hauptsignal in Fahrtrichtung (gleiche Blickrichtung) – für Vorsignale.</summary>
		private static BasicSignalController? FindHome(Vector3 worldPos, Vector3 travel, out float distance)
		{
			distance = 0f;
			BasicSignalController? best = null; float bestAlong = 2000f;
			travel.y = 0f; travel.Normalize();
			foreach (var c in All)
			{
				if (c == null || !c.Exists || c is DistantSignalController || c.Type == SignalType.Shunting) continue;
				Vector3 v = c.Position - worldPos; v.y = 0f;
				float along = Vector3.Dot(v, travel);
				if (along < 5f || along >= bestAlong) continue;
				if ((v - travel * along).magnitude > 0.3f * along + 15f) continue;
				Vector3 f = c.Definition.transform.forward; f.y = 0f;
				if (Vector3.Dot(f.normalized, travel) < 0.7f) continue;
				bestAlong = along; best = c;
			}
			distance = bestAlong;
			return best;
		}

		/// <summary>Blöcke aller Signale neu berechnen lassen (neue/entfernte Signale teilen Blöcke anders).</summary>
		private static void RefreshBlocks()
		{
			// Namens-Cache von DV Signals neu aufbauen: BasicSignalController.Destroy() trägt das Signal dort NICHT aus.
			// Ein entferntes (zerstörtes) Signal im Cache wirft beim nächsten Benennen eine NullReferenceException in
			// StationCache.Sort – und die bricht die Update-Coroutine von DV Signals komplett ab (alle Signale stehen,
			// Blöcke werden nicht mehr berechnet, Reservieren stellt keine Weichen). Neue Signale kommen so auch hinein.
			try
			{
				StationControllerCache.ClearCache();
				StationControllerCache.Generate(All.Where(c => c != null && c.Exists).ToList());
			}
			catch (Exception e) { Main.Log("Eigene Signale: Namens-Cache nicht neu aufgebaut: " + e.Message); }
			foreach (var c in All)
			{
				if (c == null || c is DistantSignalController) continue;
				// NICHT SetBlock(null): DV Signals geht an vielen Stellen davon aus, dass ein Block existiert
				// (z. B. TrackReserver.CheckShuntingReserveAnother) – ein Block = null bricht die Update-Coroutine ab.
				// Stattdessen als veraltet markieren und sofort neu berechnen lassen.
				try
				{
					c.FlagAllBlocksForUpdating();
					c.UpdateBlocks();
				}
				catch (Exception e) { Main.Log($"Eigene Signale: Block von Signal {c.Id} nicht neu berechnet: {e.Message}"); }
				c.RequestUpdate(1);
			}
		}

		// ---------- Editor ----------

		public static SignalHandle? FindAt(Ray worldRay)
		{
			BasicSignalController? best = null; float bestAlong = 250f;
			foreach (var c in All)
			{
				if (c == null || !c.Exists) continue;
				Vector3 p = c.Position + Vector3.up * 2.5f;
				Vector3 v = p - worldRay.origin;
				float along = Vector3.Dot(v, worldRay.direction);
				if (along < 0f || along >= bestAlong) continue;
				if ((v - worldRay.direction * along).magnitude > 2f) continue;
				bestAlong = along; best = c;
			}
			return best != null ? HandleOf(best) : null;
		}

		private static SignalHandle HandleOf(BasicSignalController c)
		{
			string type = c is DistantSignalController d ? (d.IsRepeater ? "Repeater" : "Distant")
				: c is TurntableSignalController ? "Turntable" : c.PrefabType.ToString();
			// Namen in dem Moment festhalten, in dem das Signal angezielt/ausgewählt wird – er wird nach der Änderung übernommen
			try { _ = c.InternalName; } catch { }
			var own = s_own.FirstOrDefault(kv => kv.Value == c).Key;
			var ownEdit = own != null ? LayoutStore.Layout.signalEdits.Find(x => x.id == own) : null;
			return new SignalHandle
			{
				controller = c,
				go = c.Definition != null ? c.Definition.gameObject : null,
				position = StaticPos(c),
				type = type,
				old = c.IsOld,
				opposite = c.PlacementInfo?.OppositeSide == true,
				canRebuild = c.PlacementInfo.HasValue,
				own = ownEdit,
				offset = ownEdit?.offset ?? 0f,
				height = ownEdit?.height ?? 0f,
				hideBase = ownEdit?.hideBase ?? false,
			};
		}

		public static bool Place(RailTrack track, Vector3 staticHit, Vector3 cameraForward, string type, bool old, bool flip, bool opposite, float offset, float height, out string error)
		{
			FreezeNames();
			if (!SignalEditor.ProjectOnTrack(track, staticHit, out Vector3 ppos, out Vector3 pfwd, out _, out int idx) || idx < 0)
			{ error = Tr.T("Gleis nicht lesbar", "Track not readable"); return false; }
			// Vorderseite zum Spieler: Züge fahren in Blickrichtung des Spielers auf das Signal zu,
			// das Signal blickt also zum Spieler (dirOut = Blickrichtung, siehe ApplyAdd)
			bool travelOut = Vector3.Dot(pfwd, cameraForward) > 0f;
			if (flip) travelOut = !travelOut;
			bool dirOut = !travelOut;
			var e = new PlacedSignalEdit
			{
				kind = "add",
				position = PlacedTrack.FromVec(ppos),
				trackId = TrackBuilder.IsOwn(track) ? SignalEditor.OwnIdOf(track) : "",
				trackName = track.name,
				dirOut = dirOut,
				type = type,
				old = old,
				opposite = opposite,
				offset = offset,
				height = height,
			};
			return AddEdit(e, out error);
		}

		// ---------- Drehscheibe ----------

		/// <summary>Nächstes Drehscheiben-Ende (Welt) zum statischen Punkt, max. 20 m von der Mitte.</summary>
		public static Vector3? TurntableEndNear(Vector3 staticHit, out TurntableRailTrack? tt, out bool atStart)
		{
			tt = null; atStart = true;
			Vector3 world = staticHit + GameAccess.OriginShift;
			float best = 20f * 20f; Vector3? res = null;
			foreach (var t in TurntableHelper.TurntableTracks)
			{
				if (t == null || t.Track == null || t.Track.curve == null || t.Track.curve.pointCount < 2) continue;
				var curve = t.Track.curve;
				Vector3 a = curve[0].position, b = curve[curve.pointCount - 1].position;
				if (((a + b) * 0.5f - world).sqrMagnitude > best) continue;
				bool s = (a - world).sqrMagnitude <= (b - world).sqrMagnitude;
				best = ((a + b) * 0.5f - world).sqrMagnitude;
				tt = t; atStart = s; res = (s ? a : b) - GameAccess.OriginShift;
			}
			return res;
		}

		public static bool PlaceTurntable(Vector3 staticHit, bool old, bool opposite, float offset, float height, out string error)
		{
			error = "";
			FreezeNames();
			var end = TurntableEndNear(staticHit, out var tt, out bool atStart);
			if (end == null || tt == null) { error = Tr.T("Keine Drehscheibe unter dem Laser", "No turntable under the laser"); return false; }
			var e = new PlacedSignalEdit
			{
				kind = "add",
				position = PlacedTrack.FromVec(end.Value),
				trackName = tt.uniqueID,
				dirOut = atStart, // wie DV Signals: Anfang → Out, Ende → In
				type = "Turntable",
				old = old,
				opposite = opposite,
				offset = offset,
				height = height,
			};
			return AddEdit(e, out error);
		}

		private static bool ApplyTurntable(PlacedSignalEdit e, Identity? ident, out string error)
		{
			error = "";
			var tt = TurntableHelper.TurntableTracks.FirstOrDefault(x => x != null && x.uniqueID == e.trackName);
			if (tt == null || tt.Track?.curve == null || tt.Track.curve.pointCount < 2) { error = Tr.T("Drehscheibe nicht gefunden", "Turntable not found"); return false; }
			var pack = SignalManager.CurrentPack;
			var def = pack?.GetTurntableSignal(e.old) ?? pack?.GetTurntableSignal(!e.old);
			if (def == null) { error = Tr.T("Das Signal-Pack hat kein Drehscheibensignal", "The signal pack has no turntable signal"); return false; }
			var track = tt.Track;
			var curve = track.curve;
			Vector3 a = curve[0].position, b = curve[curve.pointCount - 1].position; // aktuelle Lage der Bühne (Welt)
			Vector3 pos = e.dirOut ? a : b;
			Vector3 facing = (e.dirOut ? b - a : a - b).normalized;
			var dir = e.dirOut ? TrackDirection.Out : TrackDirection.In;
			var kp = track.GetKinkedPointSet();
			int index = kp?.points == null || kp.points.Length == 0 ? 0 : (e.dirOut ? 0 : kp.points.Length - 1);
			double span = kp?.points != null && kp.points.Length > 0 ? kp.points[index].span : 0;
			var inst = SignalPlacer.InstantiateFromDef(def, new Vector3d(pos), facing, e.opposite, track);
			Tweak(inst, facing, e);
			inst.transform.parent = tt.visuals; // dreht mit der Bühne
			var info = new SignalPlacementInfo(track, dir, index, span, e.opposite);
			var controller = new TurntableSignalController(inst, tt, dir, info) { IsOld = e.old };
			ShiftTrackside(controller);
			ident ??= FindIdentity(e);
			if (ident != null) ApplyIdentity(controller, ident);
			if (!string.IsNullOrEmpty(e.name)) controller.NameOverride = e.name;
			if (e.hideBase) HideBase(controller);
			s_own[e.id] = controller;
			return true;
		}

		/// <summary>
		/// Punkt auf der Bühne zum Laser (statisch): seitlich bis 4 m neben der Bühnenachse, längs bis 2 m über die Enden
		/// hinaus (dann aufs Ende begrenzt). f = Lage 0 … 1 vom Bühnenanfang.
		/// </summary>
		public static Vector3? TurntablePoint(Vector3 staticHit, out TurntableRailTrack? tt, out float f)
		{
			tt = null; f = 0f;
			Vector3 world = staticHit + GameAccess.OriginShift;
			float bestSide = 4f;
			Vector3? res = null;
			foreach (var t in TurntableHelper.TurntableTracks)
			{
				if (t == null || t.Track == null || t.Track.curve == null || t.Track.curve.pointCount < 2) continue;
				var curve = t.Track.curve;
				Vector3 a = curve[0].position, b = curve[curve.pointCount - 1].position;
				Vector3 ab = b - a; ab.y = 0f;
				float len = ab.magnitude;
				if (len < 1f) continue;
				Vector3 axis = ab / len;
				Vector3 ap = world - a; ap.y = 0f;
				float along = Vector3.Dot(ap, axis);
				if (along < -2f || along > len + 2f) continue;
				float side = (ap - axis * along).magnitude;
				if (side >= bestSide || Mathf.Abs(world.y - a.y) > 6f) continue;
				bestSide = side;
				tt = t;
				f = Mathf.Clamp01(along / len);
				res = Vector3.Lerp(a, b, f) - GameAccess.OriginShift;
			}
			return res;
		}

		public static bool PlaceOnTurntable(Vector3 staticHit, Vector3 cameraForward, string type, bool old, bool flip, bool opposite, float offset, float height, out string error)
		{
			error = "";
			if (type == "Distant" || type == "Repeater") { error = Tr.T("Vorsignale nicht auf der Drehscheibe", "No distant signals on the turntable"); return false; }
			FreezeNames();
			var end = TurntablePoint(staticHit, out var tt, out float frac);
			bool atStart = frac < 0.5f;
			if (end == null || tt == null) { error = Tr.T("Keine Drehscheibe unter dem Laser", "No turntable under the laser"); return false; }
			var curve = tt.Track.curve;
			Vector3 axis = curve[curve.pointCount - 1].position - curve[0].position; // Bühne Anfang → Ende
			// Vorderseite zum Spieler (wie auf normalen Gleisen), flip dreht
			bool dirOut = Vector3.Dot(axis, cameraForward) < 0f;
			if (flip) dirOut = !dirOut;
			var e = new PlacedSignalEdit
			{
				kind = "add",
				position = PlacedTrack.FromVec(end.Value),
				trackName = tt.uniqueID,
				turntable = true,
				ttStart = atStart,
				ttPos = frac,
				dirOut = dirOut,
				type = type,
				old = old,
				opposite = opposite,
				offset = offset,
				height = height,
			};
			return AddEdit(e, out error);
		}

		private static bool ApplyOnTurntable(PlacedSignalEdit e, Identity? ident, out string error)
		{
			error = "";
			var tt = TurntableHelper.TurntableTracks.FirstOrDefault(x => x != null && x.uniqueID == e.trackName);
			if (tt == null || tt.Track?.curve == null || tt.Track.curve.pointCount < 2) { error = Tr.T("Drehscheibe nicht gefunden", "Turntable not found"); return false; }
			var pack = SignalManager.CurrentPack;
			if (pack == null) { error = "Signal-Pack fehlt"; return false; }
			if (!Enum.TryParse(e.type, out PrefabType pt)) pt = PrefabType.Shunting;
			var def = SignalPlacer.GetForType(pack, pt, e.old) ?? pack.Signal;
			if (def == null) { error = Tr.T("Signal-Pack ohne passendes Signal", "Signal pack has no matching signal"); return false; }
			var track = tt.Track;
			var curve = track.curve;
			Vector3 a = curve[0].position, b = curve[curve.pointCount - 1].position; // aktuelle Lage der Bühne (Welt)
			Vector3 axis = (b - a).normalized;
			Vector3 facing = e.dirOut ? axis : -axis;
			var dir = e.dirOut ? TrackDirection.Out : TrackDirection.In;
			var travelDir = e.dirOut ? TrackDirection.In : TrackDirection.Out; // Züge fahren dem Signal entgegen
			var kp = track.GetKinkedPointSet();
			float frac = e.ttPos >= 0f ? Mathf.Clamp01(e.ttPos) : (e.ttStart ? 0f : 1f);
			int index = kp?.points == null || kp.points.Length == 0 ? 0 : Mathf.RoundToInt(frac * (kp.points.Length - 1));
			double span = kp?.points != null && kp.points.Length > 0 ? kp.points[kp.points.Length - 1].span * frac : 0;
			var inst = SignalPlacer.InstantiateFromDef(def, new Vector3d(Vector3.Lerp(a, b, frac)), facing, e.opposite, track);
			Tweak(inst, facing, e);
			inst.transform.parent = tt.visuals; // dreht mit der Bühne
			var info = new SignalPlacementInfo(track, dir, index, span, e.opposite);
			var controller = new TrackSignalController(inst, track, travelDir, info);
			ShiftTrackside(controller);
			controller.IsOld = e.old;
			controller.PrefabType = pt;
			controller.Type = pt switch
			{
				PrefabType.Entry => SignalType.Entry,
				PrefabType.Exit => SignalType.Exit,
				PrefabType.ExitPax => SignalType.ExitPax,
				PrefabType.ExitMainline => SignalType.ExitMainline,
				PrefabType.Shunting or PrefabType.ShuntingJunction or PrefabType.ShuntingMajor => SignalType.Shunting,
				_ => SignalType.Mainline,
			};
			ident ??= FindIdentity(e);
			if (ident != null) ApplyIdentity(controller, ident);
			Integrate(controller, ident);
			if (!string.IsNullOrEmpty(e.name)) controller.NameOverride = e.name;
			if (e.hideBase) HideBase(controller);
			s_own[e.id] = controller;
			return true;
		}

		// ---------- Versatz / Höhe ----------

		/// <summary>Richtung „weg vom Gleis“ für ein Signalmodell (wie DV Signals den Mast seitlich versetzt).</summary>
		private static Vector3 AwayDir(Signals.Common.SignalControllerDefinition def, Vector3 facing, bool opposite)
		{
			facing.y = 0f;
			if (facing.sqrMagnitude < 1e-6f) facing = def.transform.forward;
			facing.Normalize();
			float side = opposite ? -def.Offset : def.Offset;
			return Vector3.Cross(Vector3.up, facing) * (side < 0f ? -1f : 1f);
		}

		private static void Tweak(Signals.Common.SignalControllerDefinition inst, Vector3 facing, PlacedSignalEdit e)
		{
			if (Mathf.Abs(e.offset) < 0.001f && Mathf.Abs(e.height) < 0.001f) return;
			inst.transform.position += AwayDir(inst, facing, e.opposite) * e.offset + Vector3.up * e.height;
		}

		public static bool CanBuild(SignalHandle h, string type)
		{
			if (type != "Distant" && type != "Repeater") return true;
			var pack = SignalManager.CurrentPack;
			if (pack == null || (type == "Distant" ? pack.DistantSignal : (pack.RepeaterSignal ?? pack.DistantSignal)) == null) return false;
			if (h.controller is not BasicSignalController c || c.Definition == null) return false;
			// Modell blickt den Zügen entgegen → Fahrtrichtung = entgegen der Blickrichtung
			return FindHome(c.Position, -c.Definition.transform.forward, out _) != null;
		}

		public static void PreviewMove(SignalHandle h, float dOffset, float dHeight)
		{
			if (h.controller is not BasicSignalController c || c.Definition == null) return;
			var t = c.Definition.transform;
			t.position += AwayDir(c.Definition, t.forward, h.opposite) * dOffset + Vector3.up * dHeight;
		}

		// ---------- Sockel ausblenden ----------

		private static readonly string[] BaseNames = { "base", "foundation", "concrete", "footing", "pedestal", "plinth", "socle", "beton", "sockel", "fundament" };

		/// <summary>
		/// Sockel/Fundament des Signalmodells ausblenden (Renderer mit passendem Namen). Wird nichts erkannt, stehen alle
		/// Modellteile im Log – dann lässt sich die Namensliste ergänzen.
		/// </summary>
		private static void HideBase(BasicSignalController c)
		{
			if (c.Definition == null) return;
			int hidden = 0;
			var all = c.Definition.GetComponentsInChildren<Renderer>(true);
			foreach (var r in all)
			{
				if (r == null) continue;
				string n = r.name.ToLowerInvariant();
				bool match = false;
				foreach (var k in BaseNames) if (n.Contains(k)) { match = true; break; }
				if (!match) continue;
				r.enabled = false;
				hidden++;
				Main.Log($"Eigene Signale: Sockel ausgeblendet – {r.name} (Signal {c.Id})");
			}
			if (hidden == 0)
			{
				float y0 = c.Definition.transform.position.y;
				Main.Log($"Eigene Signale: Sockel von Signal {c.Id} nicht erkannt – Modellteile (Name · Unterkante/Oberkante über Gleis):");
				foreach (var r in all)
					if (r != null) Main.Log($"   {r.name} · {r.bounds.min.y - y0:0.00} / {r.bounds.max.y - y0:0.00} m");
			}
		}

		// ---------- Namen einfrieren ----------

		/// <summary>
		/// Alle Signalnamen jetzt erzeugen und zwischenspeichern. DV Signals vergibt Namen erst bei der ersten Anzeige
		/// anhand des Bahnhofs-Caches – den bauen wir nach jeder Änderung neu (mit unseren Signalen), wodurch sich die
		/// Zählung verschieben würde (D3 → D4). Eingefroren behält jedes vorhandene Signal seinen Original-Namen.
		/// </summary>
		private static void FreezeNames()
		{
			foreach (var c in All.ToList())
			{
				if (c == null || !c.Exists) continue;
				try { _ = c.InternalName; foreach (var s in c.AllSignals) _ = s.Name; } catch { }
			}
		}

		private static bool AddEdit(PlacedSignalEdit e, out string error, Identity? ident = null)
		{
			if (!ApplyAdd(e, out error, ident)) return false;
			LayoutStore.Layout.signalEdits.Add(e);
			LayoutStore.SaveQuiet();
			RefreshBlocks();
			Main.Log($"Eigenes Signal gesetzt: {e.type} bei {e.Position}");
			return true;
		}

		public static bool Remove(SignalHandle h, out string error) => Remove(h, out error, out _);

		private static bool Remove(SignalHandle h, out string error, out string removeEditId, bool keepDistants = false)
		{
			FreezeNames();
			error = ""; removeEditId = "";
			if (h.controller is not BasicSignalController c) { error = "?"; return false; }
			if (h.own != null)
			{
				LayoutStore.Layout.signalEdits.Remove(h.own);
				s_own.Remove(h.own.id);
			}
			else
			{
				var r = new PlacedSignalEdit
				{
					kind = "remove",
					position = PlacedTrack.FromVec(StaticPos(c)),
					yaw = Yaw(c),
					type = h.type,
				};
				if (c is TurntableSignalController rts && rts.Track != null)
				{
					r.trackName = rts.Track.uniqueID;          // Drehscheibe + Bühnenende statt Position (dreht mit)
					r.dirOut = rts.Direction == TrackDirection.Out;
				}
				LayoutStore.Layout.signalEdits.Add(r);
				removeEditId = r.id;
				s_identity[r.id] = Capture(c);
				s_identity[r.id].used = true; // wird gleich beim Ändern direkt übergeben, nicht über die Suche
			}
			DestroyWithDistants(c, keepDistants);
			LayoutStore.SaveQuiet();
			RefreshBlocks();
			return true;
		}

		public static SignalHandle? Rebuild(SignalHandle h, string type, bool old, bool opposite, float offset, float height, out string error, bool? hideBase = null)
		{
			error = "";
			if (h.controller is not BasicSignalController c || !c.PlacementInfo.HasValue)
			{ error = Tr.T("Platzierung unbekannt – nur Entfernen möglich", "Placement unknown – only removing possible"); return null; }
			var info = c.PlacementInfo.Value;
			var pts = info.Track.GetKinkedPointSet().points;
			var p = pts[Mathf.Clamp(info.PointIndex, 0, pts.Length - 1)];
			var e = new PlacedSignalEdit
			{
				kind = "add",
				position = PlacedTrack.FromVec((Vector3)p.position),
				trackId = TrackBuilder.IsOwn(info.Track) ? SignalEditor.OwnIdOf(info.Track) : "",
				trackName = info.Track.name,
				dirOut = info.Direction == TrackDirection.Out,
				type = type,
				old = old,
				opposite = opposite,
				name = h.own?.name ?? "",
				replaces = h.own?.replaces ?? "",
				offset = offset,
				height = height,
				hideBase = hideBase ?? h.hideBase,
			};
			if (h.own != null) e.position = (float[])h.own.position.Clone(); // eigene Signale: stufenlose Lage behalten
			if (c is TurntableSignalController tsc)
			{
				bool outDir = tsc.Direction == TrackDirection.Out;
				e.trackName = tsc.Track.uniqueID;
				e.trackId = "";
				e.position = PlacedTrack.FromVec(StaticPos(c));
				e.dirOut = outDir;
				if (type != "Turntable")
				{
					// Drehscheibensignal → andere Art (z. B. Rangiersignal) am selben Bühnenende, gleiche Blickrichtung
					if (type == "Distant" || type == "Repeater") { error = Tr.T("Auf der Drehscheibe nicht möglich", "Not possible on the turntable"); return null; }
					e.turntable = true; e.ttStart = outDir; e.ttPos = -1f;
				}
			}
			else if (h.own != null && h.own.turntable)
			{
				if (type == "Distant" || type == "Repeater") { error = Tr.T("Auf der Drehscheibe nicht möglich", "Not possible on the turntable"); return null; }
				e.trackName = h.own.trackName; e.trackId = "";
				if (type == "Turntable") e.dirOut = h.own.ttStart; // zurück zum Drehscheibensignal am näheren Bühnenende
				else { e.turntable = true; e.ttStart = h.own.ttStart; e.ttPos = h.own.ttPos; e.dirOut = h.own.dirOut; }
			}
			else if (type == "Turntable") { error = Tr.T("Nur an einer Drehscheibe möglich – dort neu setzen", "Only possible at a turntable – place it there"); return null; }
			FreezeNames();
			var ident = Capture(c); // aktuelle Nummer/Name/Vorsignale behalten (auch bei mehrfachem Ändern)
			if (!Remove(h, out error, out string removeId, keepDistants: true)) return null;
			if (h.own == null) e.replaces = removeId;
			if (!AddEdit(e, out error, ident))
			{
				// Neue Art nicht baubar (z. B. Vorsignal ohne Hauptsignal voraus) → altes Signal wiederherstellen, statt es zu verlieren
				string why = error;
				var back = Newtonsoft.Json.JsonConvert.DeserializeObject<PlacedSignalEdit>(Newtonsoft.Json.JsonConvert.SerializeObject(h.own ?? e))!;
				back.id = Guid.NewGuid().ToString("N");
				if (h.own == null)
				{
					back.type = h.type; back.old = h.old; back.opposite = h.opposite;
					if (h.type == "Turntable") back.turntable = false;
				}
				ident.used = false;
				if (!AddEdit(back, out string err2, ident)) { DestroyDistants(ident); error = why + " / " + err2; return null; }
				error = why; // Signal bleibt wie vorher, Grund wird angezeigt
				return s_own.TryGetValue(back.id, out var bc) ? HandleOf(bc) : null;
			}
			return s_own.TryGetValue(e.id, out var nc) ? HandleOf(nc) : null;
		}
	}
#endif
}
