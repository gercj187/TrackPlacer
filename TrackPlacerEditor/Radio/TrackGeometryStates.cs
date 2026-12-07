using System;
using System.Collections.Generic;
using System.Linq;
using CommsRadioAPI;
using DV;
using TrackPlacer.Data;
using TrackPlacer.Geometry;
using TrackPlacer.World;
using UnityEngine;
using InputAction = CommsRadioAPI.InputAction;

namespace TrackPlacer.Radio
{
	// ======================================================================
	// Gleis nachträglich ändern (Geometrie): Das eigene Gleis wird vorübergehend abgebaut und durchläuft
	// danach dieselben Schritte wie beim Verlegen (Höhe A/B, Bogen, Kuppe/Wanne, Überhöhung). Eingerastete
	// Enden bleiben fest. ÜBERNEHMEN baut es mit der neuen Form, VERWERFEN (oder Verlassen) baut das alte wieder.
	// ======================================================================

	internal static class TrackEditSession
	{
		private static PlacedTrack? s_track;
		private static List<PlacedMachine> s_machines = new List<PlacedMachine>();
		/// <summary>Lage des Gleises, wenn sie sich nicht als ein Bogen A–B darstellen lässt (mehrere Bögen) – bleibt dann fest.</summary>
		private static List<Anchor>? s_shape;

		public static bool Active => s_track != null;

		public static string TypeLabel => s_track != null
			? (string.IsNullOrEmpty(s_track.overlay) ? TrackTypes.Resolve(s_track.railType, s_track.baseType, s_track.style, s_track.age)?.Label : null) ?? Tr.T("Gleis", "Track")
			: TrackTypes.CurrentLabel;

		/// <summary>Beim Ändern: gespeicherte Form (Bogen, Kuppe/Wanne, Überhöhung) als Startwert.</summary>
		public static TrackDraft ApplyDefaults(TrackDraft d)
		{
			var t = s_track;
			if (t == null) return d;
			if (s_shape != null) return TrackDraft.Fixed(s_shape, d.a, d.b, t.bump, Mathf.Min(t.cantMm, CantBuilder.MaxCantMm));
			if (d.mode == TrackDraft.Mode.Free) d = d.WithParam(t.sagitta);
			else if (d.mode == TrackDraft.Mode.Both && t.handle > 0.01f) d = d.WithParam(t.handle);
			if (Mathf.Abs(t.bump) > 0.001f) d = d.WithBump(t.bump);
			if (t.cantMm >= 0.5f) d = d.WithCant(Mathf.Min(t.cantMm, CantBuilder.MaxCantMm));
			return d;
		}

		/// <summary>Kuppe/Wanne, Überhöhung und Übergangs-Handle am gespeicherten Gleis merken.</summary>
		public static void StoreShape(PlacedTrack t, TrackDraft d)
		{
			t.bump = (float)System.Math.Round(d.bump, 3);
			t.cantMm = (float)System.Math.Round(d.cantMm, 0);
			t.handle = d.mode == TrackDraft.Mode.Both ? (float)System.Math.Round(d.param, 4) : 0f;
		}

		public static AStateBehaviour Start(PlacedTrack t)
		{
			if (Active) Cancel();
			BridgeSession.Active = false;
			if (TrackBuilder.Built.TryGetValue(t.id, out var rt) && rt != null && TrackBuilder.HasVehicles(rt))
				return new TrackChangePickState(null, Tr.T("Fahrzeug auf dem Gleis", "Vehicle on the track"));

			s_machines = LayoutStore.Layout.machines.Where(m => m.trackId == t.id).ToList();
			if (!TrackBuilder.Remove(t.id, out string err))
				return new TrackChangePickState(null, Tr.T("Fehlgeschlagen:\n", "Failed:\n") + ConfirmState.Trim(err));
			s_track = t;
			PlacerSession.ShowHighlight(null);

			TrackEnd? aSnap = TrackEnds.FindFreeEndAt(t.A, TrackBuilder.AutoConnectTolerance, null!, out var ea) ? ea : (TrackEnd?)null;
			TrackEnd? bSnap = TrackEnds.FindFreeEndAt(t.B, TrackBuilder.AutoConnectTolerance, null!, out var eb) ? eb : (TrackEnd?)null;
			Vector3 a = aSnap?.position ?? t.A, b = bSnap?.position ?? t.B;
			var p = new HeightState.Points(a, aSnap, PlacerSession.GroundBelow(a), b, bSnap, PlacerSession.GroundBelow(b));
			// Lässt sich das Gleis nicht als EIN Bogen nachbilden (z. B. kilometerlang mit mehreren Bögen), bleibt seine
			// Lage fest – sonst würde aus ihm eine einzige lange Kurve.
			s_shape = null;
			var trial = PickPointState.MakeDraft(a, aSnap, b, bSnap);
			float dev = trial != null ? Deviation(t.ToAnchors(), trial.arc.anchors) : float.MaxValue;
			if (dev > 0.3f) s_shape = t.ToAnchors();
			Main.Log($"Gleis {t.id} wird geändert (A {(aSnap.HasValue ? "eingerastet" : "frei")}, B {(bSnap.HasValue ? "eingerastet" : "frei")}, " +
			         (s_shape != null ? $"Lage fest – Abweichung als Einzelbogen {dev:F1} m)" : "als Bogen änderbar)"));

			var next = HeightState.Next(p, editingB: false);
			if (next is HeightState || next is BendState) return next;
			Cancel();
			return new TrackChangePickState(null, Tr.T("Geometrie ungültig", "Invalid geometry"));
		}

		/// <summary>
		/// Originalgleis ändern: Es wird (wie beim Entfernen) ausgeblendet und durch ein eigenes Gleis mit exakt
		/// derselben Lage, demselben Gleistyp und derselben Bahnhofs-ID ersetzt; danach normale Bearbeitung.
		/// Das Ersetzen bleibt auch bei VERWERFEN bestehen (das Gleis behält dann einfach seine Form).
		/// </summary>
		/// <summary>Originalgleis umwandeln und Geometrie bearbeiten. Bei Fehler null + Grund (bleibt im Menü sichtbar).</summary>
		public static AStateBehaviour? TryStartVanilla(RailTrack v, out string? error)
		{
			error = ConvertVanilla(v, out var placed);
			if (error == null && placed == null) error = "?";
			if (error != null)
			{
				Main.Log($"Geometrie für Originalgleis '{v.name}' nicht möglich: {error.Replace("\n", " ")}");
				return null;
			}
			return Start(placed!);
		}

		/// <summary>Originalgleis durch ein eigenes Gleis gleicher Lage/Typ/ID ersetzen. Liefert eine Fehlermeldung oder null.</summary>
		internal static string? ConvertVanilla(RailTrack v, out PlacedTrack? placedOut)
		{
			placedOut = null;
			if (!VanillaTrackEditor.CanEdit(v, out string why) || !VanillaRemover.CanRemove(v, out why))
				return Tr.T("Nicht änderbar: ", "Cannot be changed: ") + why;
			var curve = v.curve;
			if (curve == null || curve.pointCount < 2) return Tr.T("Gleis nicht lesbar", "Track not readable");

			Vector3 shift = GameAccess.OriginShift;
			var edit = VanillaTrackEditor.Find(v);
			var placed = new PlacedTrack
			{
				railType = edit != null ? edit.railType : v.railType != null ? v.railType.name : "",
				baseType = edit != null ? edit.baseType : v.baseType != null ? v.baseType.name : "",
				style = edit != null ? edit.style : "ballast",
				age = edit != null ? edit.age : v.age,
				overlay = edit != null ? edit.overlay : "",
				clearVegetation = edit != null && edit.clearVegetation,
				terrain = edit != null && edit.terrain,
				terrainWidth = edit != null ? edit.terrainWidth : 3.5f,
				terrainSlope = edit != null ? edit.terrainSlope : 10f,
				terrainMaxHeight = edit != null ? edit.terrainMaxHeight : 8f,
			};
			var anchors = new List<Anchor>();
			for (int i = 0; i < curve.pointCount; i++)
			{
				var bp = curve[i];
				anchors.Add(new Anchor { position = bp.position - shift, handle1 = bp.globalHandle1 - bp.position, handle2 = bp.globalHandle2 - bp.position });
			}
			foreach (var an in anchors)
				placed.anchors.Add(new PlacedAnchor { p = PlacedTrack.FromVec(an.position), h1 = PlacedTrack.FromVec(an.handle1), h2 = PlacedTrack.FromVec(an.handle2) });
			placed.a = PlacedTrack.FromVec(anchors[0].position);
			placed.b = PlacedTrack.FromVec(anchors[anchors.Count - 1].position);
			var sampled = ArcBuilder.Sample(anchors, 1f);
			float len = 0f;
			for (int i = 1; i < sampled.Count; i++) len += new Vector2(sampled[i].x - sampled[i - 1].x, sampled[i].z - sampled[i - 1].z).magnitude;
			placed.length = len;
			float minR = ArcBuilder.MinRadius(sampled);
			placed.radius = float.IsInfinity(minR) ? 0f : minR;
			placed.sagitta = SagittaOf(sampled);

			// Bahnhofs-ID übernehmen (Jobs/Stationen finden das Gleis dann unter derselben ID)
			var logic = StationLink.LogicOf(v);
			if (logic?.ID != null && !logic.ID.IsGeneric())
			{
				object id = logic.ID;
				string? F(string n) { var t = id.GetType(); return (t.GetField(n)?.GetValue(id) ?? t.GetProperty(n)?.GetValue(id))?.ToString(); }
				placed.yardId = F("yardId") ?? "";
				placed.subYard = F("subYardId") ?? "";
				placed.number = F("orderNumber") ?? "";
				placed.trackType = F("trackType") ?? "";
				// Nur echte Bahnhofs-IDs übernehmen. IDs anderer Mods (z. B. DoubleTrack: „DOUBLETRACK-SIDING5D“) gehören
				// zu keinem Bahnhof – das Gleis wird dann ohne ID umgewandelt statt die Umwandlung zu verweigern.
				bool realStation = placed.yardId != "" && StationLink.ByYard(placed.yardId) != null;
				if (!realStation || placed.trackType == "")
				{
					if (realStation) Main.Log($"Originalgleis '{v.name}': Bahnhofs-ID {logic.ID} unvollständig – wird ohne ID umgewandelt.");
					else Main.Log($"Originalgleis '{v.name}': ID {logic.ID} gehört zu keinem Bahnhof – wird ohne ID umgewandelt.");
					placed.yardId = placed.subYard = placed.number = placed.trackType = "";
				}
			}

			string name = v.name;
			Vector3 mid = VanillaRemover.Mid(v);
			if (!VanillaRemover.Remove(v, out string err))
				return Tr.T("Fehlgeschlagen:\n", "Failed:\n") + ConfirmState.Trim(err);
			LayoutStore.AddRemovedVanilla(name, mid);
			StationLink.Reset(StationLink.VanillaKey(name));
			MachineBuilder.OnVanillaTrackRemoved(name);
			if (edit != null) LayoutStore.Layout.vanillaTrackEdits.Remove(edit);
			LayoutStore.Layout.tracks.Add(placed);
			LayoutStore.SaveQuiet();
			if (!TrackBuilder.Build(placed, out err))
			{
				PlacerSession.RebuildSaved();
				return Tr.T("Ersatzgleis nicht gebaut:\n", "Replacement not built:\n") + ConfirmState.Trim(err);
			}
			if (!string.IsNullOrEmpty(placed.yardId)) StationLink.Apply(placed, out _);
			if (placed.terrain) TerrainShaper.MarkDirty();
			Main.Log($"Originalgleis {name} durch eigenes Gleis {placed.id} ersetzt ({placed.length:F0} m{(placed.yardId != "" ? ", ID " + StationLink.FullId(placed) : "")})");
			placedOut = placed;
			return null;
		}

		/// <summary>Größter waagerechter Abstand der Punkte von a zur Linie b (abgetastet).</summary>
		private static float Deviation(List<Anchor> a, List<Anchor> b)
		{
			var pa = ArcBuilder.Sample(a, 2f);
			var pb = ArcBuilder.Sample(b, 1f);
			float max = 0f;
			foreach (var p in pa)
			{
				float best = float.MaxValue;
				foreach (var q in pb) best = Mathf.Min(best, new Vector2(p.x - q.x, p.z - q.z).sqrMagnitude);
				max = Mathf.Max(max, best);
			}
			return Mathf.Sqrt(max);
		}

		/// <summary>Pfeilhöhe der Mittellinie gegenüber der Sehne A–B (+ = links), aus abgetasteten Punkten.</summary>
		internal static float SagittaOf(List<Vector3> pts)
		{
			if (pts.Count < 3) return 0f;
			Vector3 a = pts[0], b = pts[pts.Count - 1];
			Vector2 chord = new Vector2(b.x - a.x, b.z - a.z);
			if (chord.magnitude < 0.01f) return 0f;
			Vector2 dir = chord.normalized, left = new Vector2(-dir.y, dir.x);
			Vector3 m = pts[pts.Count / 2];
			return Vector2.Dot(new Vector2(m.x - (a.x + b.x) * 0.5f, m.z - (a.z + b.z) * 0.5f), left);
		}

		/// <summary>Neue Form übernehmen und das Gleis wieder bauen.</summary>
		public static bool Commit(TrackDraft d, out string error)
		{
			var t = s_track;
			s_track = null;
			s_shape = null;
			if (t == null) { error = Tr.T("Kein Gleis in Bearbeitung", "No track being edited"); return false; }
			t.a = PlacedTrack.FromVec(d.Start);
			t.b = PlacedTrack.FromVec(d.End);
			t.sagitta = d.arc.sagitta;
			t.radius = d.arc.IsStraight || float.IsInfinity(d.arc.radius) ? 0f : d.arc.radius;
			t.length = d.arc.length;
			t.anchors.Clear();
			foreach (var an in d.arc.anchors)
				t.anchors.Add(new PlacedAnchor { p = PlacedTrack.FromVec(an.position), h1 = PlacedTrack.FromVec(an.handle1), h2 = PlacedTrack.FromVec(an.handle2) });
			StoreShape(t, d);
			bool ok = Rebuild(t, out error);
			if (t.terrain) TerrainShaper.MarkDirty();
			LayoutStore.SaveQuiet();
			return ok;
		}

		/// <summary>Abbrechen: altes Gleis unverändert wieder bauen.</summary>
		public static void Cancel()
		{
			var t = s_track;
			s_track = null;
			s_shape = null;
			if (t == null) return;
			if (!Rebuild(t, out string e)) Main.Log($"Gleis {t.id} konnte nach dem Abbrechen nicht wieder gebaut werden: {e}");
		}

		/// <summary>Verlässt man die Bearbeitungsschritte auf anderem Weg (Moduswechsel o. Ä.), das alte Gleis wiederherstellen.</summary>
		public static void CheckLeave(AStateBehaviour? next)
		{
			if (!Active) return;
			if (next is HeightState || next is BendState || next is ConfirmState || next is VerticalState || next is CantState) return;
			Cancel();
		}

		private static bool Rebuild(PlacedTrack t, out string error)
		{
			bool ok = TrackBuilder.Build(t, out error);
			if (ok && !string.IsNullOrEmpty(t.yardId)) StationLink.Apply(t, out _);
			foreach (var m in s_machines) { m.trackId = t.id; MachineBuilder.Remove(m.id); MachineBuilder.Build(m, out _); }
			s_machines = new List<PlacedMachine>();
			PlacerSession.RebuildSaved();
			return ok;
		}
	}

	/// <summary>Kuppe (Hügel) oder Wanne in der Gleismitte per Mausrad. Eingerastete Enden behalten ihre Anschluss-Steigung.</summary>
	internal sealed class VerticalState : AStateBehaviour
	{
		private readonly TrackDraft draft;

		public VerticalState(TrackDraft draft) : base(new CommsRadioState(
			titleText: Tr.T("Hügel / Wanne", "Hill / dip"),
			contentText: Describe(draft),
			actionText: Tr.Act("WEITER"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.draft = draft;
		}

		private static string Describe(TrackDraft d)
		{
			Profile.EndGrades(d.arc, out float gA, out float gB);
			string grades = Tr.T($"Steigung A {Fmt.M(gA * 1000f, 0)} ‰ · B {Fmt.M(gB * 1000f, 0)} ‰", $"Grade A {Fmt.M(gA * 1000f, 0)} ‰ · B {Fmt.M(gB * 1000f, 0)} ‰");
			if (Mathf.Abs(d.bump) < 0.005f) return Tr.T("Ohne Hügel/Wanne\n", "No hill/dip\n") + grades + Tr.T("\nMausrad = hoch/runter", "\nWheel = up/down");
			float r = d.arc.length * d.arc.length / (16f * Mathf.Abs(d.bump));
			string what = d.bump > 0 ? Tr.T($"Hügel +{Fmt.M(d.bump, 2)} m", $"Hill +{Fmt.M(d.bump, 2)} m") : Tr.T($"Wanne {Fmt.M(d.bump, 2)} m", $"Dip {Fmt.M(d.bump, 2)} m");
			return what + Tr.T($" · R ≈ {Fmt.M(r, 0)} m\n", $" · R ≈ {Fmt.M(r, 0)} m\n") + grades;
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			PlacerSession.HideCursor();
			PlacerSession.ShowDraft(draft);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Activate) { utility.PlaySound(VanillaSoundCommsRadio.Confirm); return new ConfirmState(draft, 2); }
			// wie bei der Höhe: Mausrad vom Körper weg = höher
			float dir = (action == InputAction.Up ? -1f : 1f) * (Main.Settings.invertScroll ? -1f : 1f);
			float b = draft.bump + dir * PlacerSession.NextStep();
			// beim Wechsel Kuppe ↔ Wanne einmal bei 0 (gleichmäßige Steigung) anhalten
			if (Mathf.Abs(draft.bump) > 0.0005f && Mathf.Sign(b) != Mathf.Sign(draft.bump)) b = 0f;
			b = Mathf.Clamp(b, -draft.arc.length * 0.1f, draft.arc.length * 0.1f);
			return new VerticalState(draft.WithBump(b));
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next) => TrackEditSession.CheckLeave(next);
	}

	/// <summary>Überhöhung in mm per Mausrad (5 mm, mit Shift/Strg gröber, max. 209 mm ≈ 8°). Wirkt nur im Bogen.</summary>
	internal sealed class CantState : AStateBehaviour
	{
		private readonly TrackDraft draft;

		public CantState(TrackDraft draft) : base(new CommsRadioState(
			titleText: Tr.T("Kippen (Überhöhung)", "Tilt (cant)"),
			contentText: Describe(draft),
			actionText: Tr.Act("WEITER"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.draft = draft;
		}

		private static string Describe(TrackDraft d)
		{
			if (d.arc.IsStraight || float.IsInfinity(d.arc.radius)) return Tr.T("Gerade: Überhöhung\nnur im Bogen möglich", "Straight: cant only\npossible in curves");
			if (d.cantMm < 0.5f) return Tr.T($"Keine Überhöhung\nR {Fmt.M(d.arc.radius, 0)} m\nMausrad = mehr/weniger", $"No cant\nR {Fmt.M(d.arc.radius, 0)} m\nWheel = more/less");
			float deg = Mathf.Asin(Mathf.Clamp(d.cantMm / 1000f / CantBuilder.RailBase, 0f, 0.5f)) * Mathf.Rad2Deg;
			float ramp = CantBuilder.RampLength(d.cantMm, d.arc.length);
			float v = CantBuilder.BalanceSpeed(d.cantMm, d.arc.radius);
			return Tr.T($"{Fmt.M(d.cantMm, 0)} mm ({Fmt.M(deg, 1)}°) · R {Fmt.M(d.arc.radius, 0)} m\nRampe je Ende ≈ {Fmt.M(ramp, 0)} m\nausgeglichen bei ≈ {Fmt.M(v, 0)} km/h",
				$"{Fmt.M(d.cantMm, 0)} mm ({Fmt.M(deg, 1)}°) · R {Fmt.M(d.arc.radius, 0)} m\nRamp per end ≈ {Fmt.M(ramp, 0)} m\nbalanced at ≈ {Fmt.M(v, 0)} km/h");
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			PlacerSession.HideCursor();
			PlacerSession.ShowDraft(draft);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Activate) { utility.PlaySound(VanillaSoundCommsRadio.Confirm); return new ConfirmState(draft, 0); }
			if (draft.arc.IsStraight) return this;
			float dir = (action == InputAction.Up ? -1f : 1f) * (Main.Settings.invertScroll ? -1f : 1f);
			float factor = Mathf.Clamp(PlacerSession.NextStep() / Mathf.Max(0.001f, Main.Settings.stepNormal), 1f, 5f);
			float c = Mathf.Clamp(Mathf.Round((draft.cantMm + dir * 5f * factor) / 5f) * 5f, 0f, CantBuilder.MaxCantMm);
			return new CantState(draft.WithCant(c));
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next) => TrackEditSession.CheckLeave(next);
	}

	// ======================================================================
	// Parallelgleis: vorhandenes Gleis (eigen oder Original) anzielen → Abstand per Mausrad → bauen.
	// Das neue Gleis folgt dem Bezugsgleis in Lage und Höhe (seitlich versetzt; im Bogen ergibt das automatisch
	// den größeren bzw. kleineren Radius).
	// ======================================================================

	internal static class ParallelTrack
	{
		public static float Distance = 4.5f;
		public const float MinDistance = 3.0f, MaxDistance = 30f;

		/// <summary>Beim Verlegen: 0 = 1 Gleis, 1 = 2 Gleise (zweites rechts), 2 = 2 Gleise (zweites links), in Richtung A→B.</summary>
		public static int LayMode;

		public static string LayModeLabel => LayMode switch
		{
			1 => Tr.T("2 Gleise · zweites rechts", "2 tracks · second on the right"),
			2 => Tr.T("2 Gleise · zweites links", "2 tracks · second on the left"),
			_ => Tr.T("1 Gleis", "1 track"),
		};

		/// <summary>Zusatzgleise zu einem Entwurf (leer, wenn aus oder beim Ändern eines Gleises).</summary>
		public static List<ArcResult> Extras(TrackDraft d)
		{
			var list = new List<ArcResult>();
			if (LayMode == 0 || TrackEditSession.Active || BridgeSession.Active) return list;
			var tangents = new List<Vector3>();
			var pts = ArcBuilder.Sample(d.arc.anchors, 0.5f, tangents);
			if (pts.Count < 2) return list;
			if (LayMode == 1) list.Add(Offset(pts, tangents, Distance));
			if (LayMode == 2) list.Add(Offset(pts, tangents, -Distance));
			return list;
		}

		/// <summary>Abgetastete Mittellinie (statisch) samt Tangenten des Bezugsgleises.</summary>
		public static bool Sample(TrackRef r, out List<Vector3> pts, out List<Vector3> tangents)
		{
			pts = new List<Vector3>(); tangents = new List<Vector3>();
			if (r.own != null)
			{
				pts = ArcBuilder.Sample(r.own.ToAnchors(), 0.5f, tangents);
				return pts.Count >= 2;
			}
			var ps = r.vanilla?.GetKinkedPointSet();
			if (ps?.points == null || ps.points.Length < 2) return false;
			// Punkt-Sets liegen bereits in statischen Koordinaten (wie die Markierung in PlacerSession.PointsOf)
			foreach (var p in ps.points) { pts.Add((Vector3)p.position); tangents.Add(((Vector3)p.forward).normalized); }
			return true;
		}

		/// <summary>Seite, auf der ein Punkt neben dem Gleis liegt: +1 = rechts (in Laufrichtung des Bezugsgleises), −1 = links.</summary>
		public static float SideOf(List<Vector3> pts, List<Vector3> tangents, Vector3 hit)
		{
			int best = 0; float bestD = float.MaxValue;
			for (int i = 0; i < pts.Count; i++)
			{
				float d = new Vector2(pts[i].x - hit.x, pts[i].z - hit.z).sqrMagnitude;
				if (d < bestD) { bestD = d; best = i; }
			}
			Vector3 t = tangents[best];
			Vector3 right = new Vector3(t.z, 0f, -t.x);
			return Vector3.Dot(hit - pts[best], right) >= 0f ? 1f : -1f;
		}

		/// <summary>Versetzte Ankerkette (Anker etwa alle 8 m, Handles aus den Tangenten).</summary>
		public static ArcResult Offset(List<Vector3> pts, List<Vector3> tangents, float signedDistance)
		{
			var q = new List<Vector3>(pts.Count);
			for (int i = 0; i < pts.Count; i++)
			{
				Vector3 t = tangents[i];
				Vector3 right = new Vector3(t.z, 0f, -t.x).normalized;
				q.Add(pts[i] + right * signedDistance);
			}
			var s = new float[q.Count];
			for (int i = 1; i < q.Count; i++) s[i] = s[i - 1] + new Vector2(q[i].x - q[i - 1].x, q[i].z - q[i - 1].z).magnitude;
			float L = s[q.Count - 1];

			int pieces = Mathf.Max(1, Mathf.CeilToInt(L / 8f));
			var idx = new List<int> { 0 };
			for (int k = 1; k < pieces; k++)
			{
				float target = L * k / pieces;
				int i = System.Array.FindIndex(s, x => x >= target);
				if (i > idx[idx.Count - 1] && i < q.Count - 1) idx.Add(i);
			}
			idx.Add(q.Count - 1);

			var result = new ArcResult();
			for (int k = 0; k < idx.Count; k++)
			{
				int i = idx[k];
				Vector3 t = tangents[i];
				float th = new Vector2(t.x, t.z).magnitude;
				Vector3 dir = th > 1e-4f ? t / th : Vector3.forward; // horizontaler Anteil = 1, y = Steigung
				float prev = k > 0 ? (s[i] - s[idx[k - 1]]) / 3f : (s[idx[1]] - s[i]) / 3f;
				float next = k < idx.Count - 1 ? (s[idx[k + 1]] - s[i]) / 3f : prev;
				result.anchors.Add(new Anchor { position = q[i], handle1 = -dir * prev, handle2 = dir * next });
			}
			result.length = L;
			var sampled = ArcBuilder.Sample(result.anchors, 1f);
			result.radius = ArcBuilder.MinRadius(sampled);
			// Pfeilhöhe der Mittellinie gegenüber der Sehne (für „Gleis ändern“ im freien Modus)
			Vector3 a = q[0], b = q[q.Count - 1];
			result.sagitta = TrackEditSession.SagittaOf(q);
			result.gradePermille = L > 0.01f ? (b.y - a.y) / L * 1000f : 0f;
			return result;
		}
	}

	internal sealed class ParallelPickState : AStateBehaviour
	{
		private readonly TrackRef? target;

		public ParallelPickState(TrackRef? target, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Parallelgleis", "Parallel track"),
			contentText: (message != null ? message + "\n" : "") + (target == null
				? Tr.T("Laser auf das Bezugsgleis\n(Seite = wo du hinzielst)\nMausrad = Menü", "Aim at the reference track\n(side = where you aim)\nWheel = menu")
				: Tr.T($"{(target.own != null ? "Eigenes Gleis" : "Originalgleis")}\nKlick = Parallelgleis auf dieser Seite", $"{(target.own != null ? "Own track" : "Original track")}\nClick = parallel track on this side")),
			actionText: Tr.Act(target == null ? "ZIELEN" : "WEITER"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.target = target;
		}

		public override AStateBehaviour OnUpdate(CommsRadioUtility utility)
		{
			PlacerSession.UpdateHit(utility.SignalOrigin, allowSnap: false);
			Vector3? pos = PlacerSession.GroundHit ?? PlacerSession.Hit;
			var t = pos.HasValue ? PlacerSession.FindTrackRef(pos.Value) : null;
			if (t != null && t.Same(target) || t == null && target == null) return this;
			PlacerSession.HighlightTrackRef(t);
			return new ParallelPickState(t);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action != InputAction.Activate) return PlacerMenu.Return();
			if (target == null) { utility.PlaySound(VanillaSoundCommsRadio.Cancel); return PlacerMenu.Return(); }
			if (!ParallelTrack.Sample(target, out var pts, out var tangents)) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return new ParallelPickState(null, Tr.T("Gleis nicht lesbar", "Track not readable")); }
			Vector3 hit = PlacerSession.GroundHit ?? PlacerSession.Hit ?? pts[0];
			float side = ParallelTrack.SideOf(pts, tangents, hit);
			utility.PlaySound(VanillaSoundCommsRadio.Confirm);
			return new ParallelState(target, pts, tangents, side, 0);
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not ParallelPickState) PlacerSession.ShowHighlight(null);
			PlacerSession.HideCursor();
		}
	}

	/// <summary>Abstand per Mausrad (Gleismitte zu Gleismitte), Klick = Menü BAUEN / SEITE / ABSTAND / VERWERFEN.</summary>
	internal sealed class ParallelState : AStateBehaviour
	{
		private static readonly string[] Options = { "ABSTAND", "BAUEN", "SEITE WECHSELN", "VERWERFEN" };
		private readonly TrackRef reference;
		private readonly List<Vector3> pts, tangents;
		private readonly float side;
		private readonly int sel;
		private readonly ArcResult arc;

		public ParallelState(TrackRef reference, List<Vector3> pts, List<Vector3> tangents, float side, int sel)
			: this(reference, pts, tangents, side, sel, ParallelTrack.Offset(pts, tangents, side * ParallelTrack.Distance)) { }

		private ParallelState(TrackRef reference, List<Vector3> pts, List<Vector3> tangents, float side, int sel, ArcResult arc) : base(new CommsRadioState(
			titleText: Tr.T("Parallelgleis", "Parallel track"),
			contentText: Describe(side, arc, sel),
			actionText: Tr.Act(Options[sel]),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.reference = reference; this.pts = pts; this.tangents = tangents; this.side = side; this.sel = sel; this.arc = arc;
		}

		private static bool Tight(ArcResult a) => a.radius < Main.Settings.minRadius;

		private static string Describe(float side, ArcResult a, int sel)
		{
			string s = side > 0 ? Tr.T("rechts", "right") : Tr.T("links", "left");
			string r = float.IsInfinity(a.radius) ? "∞" : Fmt.M(a.radius, 0);
			string line1 = Tr.T($"Abstand {Fmt.M(ParallelTrack.Distance, 2)} m {s}", $"Distance {Fmt.M(ParallelTrack.Distance, 2)} m {s}");
			string line2 = Tr.T($"L {Fmt.M(a.length, 0)} m · min. R {r} m{(Tight(a) ? " ZU ENG!" : "")}", $"L {Fmt.M(a.length, 0)} m · min. R {r} m{(Tight(a) ? " TOO TIGHT!" : "")}");
			string hint = sel == 0 ? Tr.T("Mausrad = Abstand · Klick = Menü", "Wheel = distance · Click = menu") : Tr.T("Mausrad = Auswahl", "Wheel = select");
			return line1 + "\n" + line2 + "\n" + hint;
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			PlacerSession.HideCursor();
			PlacerSession.ShowAnchors(arc.anchors, Tight(arc));
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (sel == 0 && action != InputAction.Activate)
			{
				float dir = (action == InputAction.Up ? -1f : 1f) * (Main.Settings.invertScroll ? -1f : 1f);
				float step = Mathf.Min(5f, PlacerSession.NextStep() * 25f); // normal 0,25 m · Shift 2,5 m
				ParallelTrack.Distance = Mathf.Clamp(Mathf.Round((ParallelTrack.Distance + dir * step) * 100f) / 100f, ParallelTrack.MinDistance, ParallelTrack.MaxDistance);
				return new ParallelState(reference, pts, tangents, side, 0);
			}
			if (action == InputAction.Up) return new ParallelState(reference, pts, tangents, side, (sel + Options.Length - 1) % Options.Length, arc);
			if (action == InputAction.Down) return new ParallelState(reference, pts, tangents, side, (sel + 1) % Options.Length, arc);

			switch (sel)
			{
				case 0: return new ParallelState(reference, pts, tangents, side, 1, arc); // Klick beim Abstand = Menü
				case 2: return new ParallelState(reference, pts, tangents, -side, 2);
				case 3:
					utility.PlaySound(VanillaSoundCommsRadio.Cancel);
					PlacerSession.ClearEdit();
					return new ParallelPickState(null);
			}

			// BAUEN: Gleistyp wie das eigene Bezugsgleis, sonst der aktuell gewählte
			var own = reference.own;
			var type = own == null ? TrackTypes.Current : null;
			var saved = LayoutStore.Add(arc.anchors[0].position, arc.anchors[arc.anchors.Count - 1].position, arc,
				own != null ? own.railType : type?.RailName ?? "", own != null ? own.baseType : type?.BaseName ?? "",
				own != null ? own.overlay : "", own != null ? own.style : type?.StyleId ?? "ballast", own != null ? own.age : type?.age ?? -1f);
			if (own != null) saved.cantMm = own.cantMm; // gleicher Bogen → gleiche Überhöhung
			LayoutStore.SaveQuiet();
			bool ok = TrackBuilder.Build(saved, out string error);
			PlacerSession.RebuildSaved();
			PlacerSession.ClearEdit();
			utility.PlaySound(ok ? VanillaSoundCommsRadio.Confirm : VanillaSoundCommsRadio.Warning);
			return new ParallelPickState(null, ok ? Tr.T($"Gebaut, {Fmt.M(arc.length, 0)} m", $"Built, {Fmt.M(arc.length, 0)} m") : Tr.T("Gespeichert, Bau fehlgeschl.\n", "Saved, build failed\n") + ConfirmState.Trim(error));
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not ParallelState) PlacerSession.ClearEdit();
		}
	}
	/// <summary>Was „Erdreich anpassen“ bearbeitet: eigenes Gleis, Spielgleis, eigene Weiche oder Spielweiche.</summary>
	internal sealed class TerrainTarget
	{
		public Func<(bool on, float width, float slope, float max)> Get = () => (false, 3.5f, 10f, 8f);
		public Action<bool, float, float, float> Set = (a, b, c, d) => { };
		public Func<AStateBehaviour> Back = () => PlacerMenu.Return();
		public string Title = Tr.T("Erdreich anpassen", "Adapt ground");
		/// <summary>Zustände, bei deren Betreten die Markierung stehen bleibt.</summary>
		public Func<AStateBehaviour?, bool> KeepHighlight = n => false;

		private static void Done() { LayoutStore.SaveQuiet(); TerrainShaper.MarkDirty(); }

		public static TerrainTarget ForTrack(TrackRef r) => new TerrainTarget
		{
			Get = () =>
			{
				if (r.own != null) return (r.own.terrain, r.own.terrainWidth, r.own.terrainSlope, r.own.terrainMaxHeight);
				var e = VanillaTrackEditor.Find(r.vanilla);
				return e != null ? (e.terrain, e.terrainWidth, e.terrainSlope, e.terrainMaxHeight) : (false, 3.5f, 10f, 8f);
			},
			Set = (on, width, slope, max) =>
			{
				if (r.own != null) { r.own.terrain = on; r.own.terrainWidth = width; r.own.terrainSlope = slope; r.own.terrainMaxHeight = max; }
				else if (r.vanilla != null)
				{
					var e = VanillaTrackEditor.GetOrCreate(r.vanilla);
					e.terrain = on; e.terrainWidth = width; e.terrainSlope = slope; e.terrainMaxHeight = max;
				}
				Done();
			},
			Back = () => new TrackEditState(r, Mathf.Max(0, TrackEditState.IndexOf(r, "ERDREICH"))),
			KeepHighlight = n => n is TrackEditState,
		};

		public static TerrainTarget ForSwitch(PlacedSwitch s) => new TerrainTarget
		{
			Title = Tr.T("Erdreich (Weiche)", "Ground (switch)"),
			Get = () => (s.terrain, s.terrainWidth, s.terrainSlope, s.terrainMaxHeight),
			Set = (on, width, slope, max) => { s.terrain = on; s.terrainWidth = width; s.terrainSlope = slope; s.terrainMaxHeight = max; Done(); },
			Back = () => new SwitchChangeState(s, SwitchChangeState.IndexOf("ERDREICH")),
			KeepHighlight = n => n is SwitchChangeState,
		};

		public static TerrainTarget ForVanillaSwitch(VanillaSwitchEditor.Info w) => new TerrainTarget
		{
			Title = Tr.T("Erdreich (Spielweiche)", "Ground (game switch)"),
			Get = () =>
			{
				var e = VanillaSwitchEditor.Find(w);
				return e != null ? (e.terrain, e.terrainWidth, e.terrainSlope, e.terrainMaxHeight) : (false, 3.5f, 10f, 8f);
			},
			Set = (on, width, slope, max) =>
			{
				var e = VanillaSwitchEditor.GetOrCreate(w);
				e.terrain = on; e.terrainWidth = width; e.terrainSlope = slope; e.terrainMaxHeight = max;
				VanillaSwitchEditor.CleanUp(e);
				Done();
			},
			Back = () => new VanillaSwitchChangeState(w, VanillaSwitchChangeState.IndexOf("ERDREICH")),
			KeepHighlight = n => n is VanillaSwitchChangeState,
		};
	}

	/// <summary>Erdreich anpassen (Gleis oder Weiche): an/aus, Planum-Breite, Böschungsbreite, max. Auftrag/Abtrag.</summary>
	internal sealed class TerrainEditState : AStateBehaviour
	{
		private static readonly string[] Options = { "TOGGLE", "PLANUM", "BÖSCHUNG", "MAX. HÖHE", "FERTIG" };
		/// <summary>Höchster Damm/Einschnitt. Letzte Stufe = unbegrenzt (gespeichert als 10 000 m, JSON kennt kein ∞).</summary>
		private static readonly float[] Heights = { 2f, 4f, 8f, 12f, 20f, 30f, 50f, 75f, 100f, Unlimited };
		public const float Unlimited = 10000f;
		private static readonly float[] Widths = { 2.5f, 3.5f, 5f, 7f, 10f, 15f };
		private static readonly float[] Slopes = { 5f, 10f, 15f, 20f };
		private readonly TerrainTarget target;
		private readonly int sel;

		public static bool IsOn(TrackRef r) => r.own != null ? r.own.terrain : VanillaTrackEditor.Find(r.vanilla)?.terrain == true;

		private static float Next(float[] steps, float cur)
		{
			foreach (var x in steps) if (x > cur + 0.01f) return x;
			return steps[0];
		}

		public TerrainEditState(TrackRef target, int sel) : this(TerrainTarget.ForTrack(target), sel) { }

		public TerrainEditState(TerrainTarget target, int sel) : base(new CommsRadioState(
			titleText: target.Title,
			contentText: Describe(target),
			actionText: Tr.Act(Label(target, sel)),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.target = target; this.sel = sel;
		}

		private static string Label(TerrainTarget t, int sel) => Options[sel] switch
		{
			"TOGGLE" => t.Get().on ? "ORIGINAL" : "ANPASSEN",
			"PLANUM" => "PLANUM",
			"BÖSCHUNG" => "BÖSCHUNG",
			"MAX. HÖHE" => "MAX. HÖHE",
			_ => "FERTIG",
		};

		public static string MaxLabel(float max) => max >= 1000f ? Tr.T("unbegrenzt", "unlimited") : Tr.T($"max. {Fmt.M(max, 0)} m", $"max. {Fmt.M(max, 0)} m");

		private static string Describe(TerrainTarget t)
		{
			var (on, width, slope, max) = t.Get();
			return Tr.T($"{(on ? "Angepasst (Damm/Einschnitt)" : "Gelände unverändert")}\nPlanum ±{Fmt.M(width, 1)} m · Böschung {Fmt.M(slope, 0)} m\nAuf-/Abtrag {MaxLabel(max)}{(max >= 1000f ? "" : " (darüber: Brücke)")}",
				$"{(on ? "Adapted (embankment/cutting)" : "Ground unchanged")}\nFormation ±{Fmt.M(width, 1)} m · slope {Fmt.M(slope, 0)} m\nFill/cut {MaxLabel(max)}{(max >= 1000f ? "" : " (beyond: bridge)")}");
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up) return new TerrainEditState(target, (sel + Options.Length - 1) % Options.Length);
			if (action == InputAction.Down) return new TerrainEditState(target, (sel + 1) % Options.Length);
			var (on, width, slope, max) = target.Get();
			switch (Options[sel])
			{
				case "TOGGLE": target.Set(!on, width, slope, max); break;
				case "PLANUM": target.Set(on, Next(Widths, width), slope, max); break;
				case "BÖSCHUNG": target.Set(on, width, Next(Slopes, slope), max); break;
				case "MAX. HÖHE": target.Set(on, width, slope, Next(Heights, max)); break;
				default:
					utility.PlaySound(VanillaSoundCommsRadio.Confirm);
					return target.Back();
			}
			utility.PlaySound(VanillaSoundCommsRadio.Confirm);
			return new TerrainEditState(target, sel);
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not TerrainEditState && !target.KeepHighlight(next)) PlacerSession.ShowHighlight(null);
		}
	}

	/// <summary>Nach Punkt B: 1 Gleis oder 2 Gleise (zweites rechts/links), beide werden als Vorschau gezeigt.</summary>
	internal sealed class TrackCountState : AStateBehaviour
	{
		private readonly HeightState.Points p;

		public TrackCountState(HeightState.Points p) : base(new CommsRadioState(
			titleText: Tr.T("Anzahl Gleise", "Number of tracks"),
			contentText: ParallelTrack.LayModeLabel + (ParallelTrack.LayMode != 0 ? Tr.T($"\nAbstand {Fmt.M(ParallelTrack.Distance, 2)} m", $"\nSpacing {Fmt.M(ParallelTrack.Distance, 2)} m") : "") + Tr.T("\nMausrad = Auswahl", "\nWheel = select"),
			actionText: Tr.Act("WEITER"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.p = p;
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			PlacerSession.HideCursor();
			var d = PickPointState.MakeDraft(p.a, p.aSnap, p.b, p.bSnap);
			if (d != null) PlacerSession.ShowDraft(d); else PlacerSession.ShowStraight(p.a, p.b);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up) { ParallelTrack.LayMode = (ParallelTrack.LayMode + 2) % 3; return new TrackCountState(p); }
			if (action == InputAction.Down) { ParallelTrack.LayMode = (ParallelTrack.LayMode + 1) % 3; return new TrackCountState(p); }
			utility.PlaySound(VanillaSoundCommsRadio.Confirm);
			return ParallelTrack.LayMode != 0 ? new TrackSpacingState(p) : HeightState.Next(p, editingB: false);
		}
	}

	/// <summary>Gleisabstand (Mitte–Mitte) per Mausrad, Klick = weiter zu den Höhen.</summary>
	internal sealed class TrackSpacingState : AStateBehaviour
	{
		private readonly HeightState.Points p;

		public TrackSpacingState(HeightState.Points p) : base(new CommsRadioState(
			titleText: Tr.T("Gleisabstand", "Track spacing"),
			contentText: Tr.T($"{Fmt.M(ParallelTrack.Distance, 2)} m (Mitte–Mitte)\n{ParallelTrack.LayModeLabel}\nMausrad = Abstand", $"{Fmt.M(ParallelTrack.Distance, 2)} m (centre–centre)\n{ParallelTrack.LayModeLabel}\nWheel = spacing"),
			actionText: Tr.Act("WEITER"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.p = p;
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			var d = PickPointState.MakeDraft(p.a, p.aSnap, p.b, p.bSnap);
			if (d != null) PlacerSession.ShowDraft(d);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Activate) { utility.PlaySound(VanillaSoundCommsRadio.Confirm); return HeightState.Next(p, editingB: false); }
			float dir = (action == InputAction.Up ? -1f : 1f) * (Main.Settings.invertScroll ? -1f : 1f);
			float step = Mathf.Min(5f, PlacerSession.NextStep() * 25f); // normal 0,25 m · Shift 2,5 m
			ParallelTrack.Distance = Mathf.Clamp(Mathf.Round((ParallelTrack.Distance + dir * step) * 100f) / 100f, ParallelTrack.MinDistance, ParallelTrack.MaxDistance);
			return new TrackSpacingState(p);
		}
	}
	// ======================================================================
	// Gleis teilen: eigenes oder Originalgleis an einer Stelle in zwei Gleise auftrennen (z. B. um ein Stück
	// herauszunehmen und eine Weiche einzusetzen). Originalgleise werden dabei in eigene Gleise umgewandelt.
	// ======================================================================

	internal static class TrackSplitter
	{
		/// <summary>Nächster Punkt auf der Ankerkette: Segment-Index und Parameter t (waagerecht gemessen).</summary>
		public static bool Nearest(List<Anchor> an, Vector3 at, out int seg, out float t, out Vector3 point)
		{
			seg = -1; t = 0f; point = at;
			float best = float.MaxValue;
			for (int i = 0; i + 1 < an.Count; i++)
			{
				Vector3 p0 = an[i].position, p1 = p0 + an[i].handle2, p3 = an[i + 1].position, p2 = p3 + an[i + 1].handle1;
				float len = Vector3.Distance(p0, p1) + Vector3.Distance(p1, p2) + Vector3.Distance(p2, p3);
				int n = Mathf.Clamp(Mathf.CeilToInt(len / 0.25f), 8, 4000);
				for (int k = 0; k <= n; k++)
				{
					float u = (float)k / n;
					Vector3 q = Cubic(p0, p1, p2, p3, u);
					float d = new Vector2(q.x - at.x, q.z - at.z).sqrMagnitude;
					if (d < best) { best = d; seg = i; t = u; point = q; }
				}
			}
			return seg >= 0;
		}

		public static bool Split(PlacedTrack t, Vector3 at, out string error)
		{
			error = "";
			var an = t.ToAnchors();
			if (!Nearest(an, at, out int seg, out float u, out Vector3 m)) { error = Tr.T("Gleis nicht lesbar", "Track not readable"); return false; }
			if (Vector3.Distance(m, an[0].position) < 3f || Vector3.Distance(m, an[an.Count - 1].position) < 3f)
			{ error = Tr.T("Zu nah am Gleisende", "Too close to the track end"); return false; }
			if (TrackBuilder.Built.TryGetValue(t.id, out var rt) && rt != null && TrackBuilder.HasVehicles(rt))
			{ error = Tr.T("Fahrzeug auf dem Gleis", "Vehicle on the track"); return false; }

			// De-Casteljau-Teilung des getroffenen Segments
			Vector3 p0 = an[seg].position, p1 = p0 + an[seg].handle2, p3 = an[seg + 1].position, p2 = p3 + an[seg + 1].handle1;
			Vector3 a1 = Vector3.Lerp(p0, p1, u), b1 = Vector3.Lerp(p1, p2, u), c1 = Vector3.Lerp(p2, p3, u);
			Vector3 a2 = Vector3.Lerp(a1, b1, u), b2 = Vector3.Lerp(b1, c1, u);
			Vector3 mid = Vector3.Lerp(a2, b2, u);

			var first = new List<Anchor>();
			for (int i = 0; i <= seg; i++) first.Add(an[i]);
			var f0 = first[seg]; f0.handle2 = a1 - p0; first[seg] = f0;
			first.Add(new Anchor { position = mid, handle1 = a2 - mid, handle2 = b2 - mid });

			var second = new List<Anchor> { new Anchor { position = mid, handle1 = a2 - mid, handle2 = b2 - mid } };
			var s0 = an[seg + 1]; s0.handle1 = c1 - p3; second.Add(s0);
			for (int i = seg + 2; i < an.Count; i++) second.Add(an[i]);

			var machines = LayoutStore.Layout.machines.Where(x => x.trackId == t.id).ToList();
			if (!TrackBuilder.Remove(t.id, out error)) return false;

			// erstes Stück behält die ID des Gleises (Bahnhofs-ID, Lademaschinen, Schilder), zweites ist neu
			var t2 = new PlacedTrack
			{
				railType = t.railType, baseType = t.baseType, style = t.style, age = t.age, overlay = t.overlay, overlayWidth = t.overlayWidth,
				clearVegetation = t.clearVegetation, cantMm = t.cantMm, terrain = t.terrain, terrainWidth = t.terrainWidth, terrainSlope = t.terrainSlope, terrainMaxHeight = t.terrainMaxHeight,
			};
			SetShape(t, first);
			SetShape(t2, second);
			t.bump = 0f; t.handle = 0f;
			LayoutStore.Layout.tracks.Add(t2);
			LayoutStore.SaveQuiet();

			bool ok1 = TrackBuilder.Build(t, out string e1);
			bool ok2 = TrackBuilder.Build(t2, out string e2);
			if (ok1 && !string.IsNullOrEmpty(t.yardId)) StationLink.Apply(t, out _);
			foreach (var mm in machines) { mm.trackId = t.id; MachineBuilder.Remove(mm.id); MachineBuilder.Build(mm, out _); }
			if (t.terrain) TerrainShaper.MarkDirty();
			PlacerSession.RebuildSaved();
			Main.Log($"Gleis {t.id} geteilt: {t.length:F0} m + {t2.length:F0} m (neu {t2.id})");
			error = !ok1 ? e1 : !ok2 ? e2 : "";
			return ok1 && ok2;
		}

		internal static void SetShape(PlacedTrack t, List<Anchor> an)
		{
			t.anchors.Clear();
			foreach (var x in an)
				t.anchors.Add(new PlacedAnchor { p = PlacedTrack.FromVec(x.position), h1 = PlacedTrack.FromVec(x.handle1), h2 = PlacedTrack.FromVec(x.handle2) });
			t.a = PlacedTrack.FromVec(an[0].position);
			t.b = PlacedTrack.FromVec(an[an.Count - 1].position);
			var pts = ArcBuilder.Sample(an, 1f);
			float len = 0f;
			for (int i = 1; i < pts.Count; i++) len += new Vector2(pts[i].x - pts[i - 1].x, pts[i].z - pts[i - 1].z).magnitude;
			t.length = len;
			float r = ArcBuilder.MinRadius(pts);
			t.radius = float.IsInfinity(r) ? 0f : r;
			t.sagitta = TrackEditSession.SagittaOf(pts);
		}

		private static Vector3 Cubic(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
		{
			float u = 1f - t;
			return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
		}
	}

	internal sealed class TrackSplitState : AStateBehaviour
	{
		private readonly TrackRef? target;

		public TrackSplitState(TrackRef? target, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Gleis teilen", "Split track"),
			contentText: (message != null ? message + "\n" : "") + (target == null
				? Tr.T("Laser auf die Stelle im Gleis\nMausrad = Menü", "Aim at the spot on the track\nWheel = menu")
				: Tr.T($"{(target.own != null ? "Eigenes Gleis" : "Originalgleis (wird umgewandelt)")}\nKlick = hier teilen", $"{(target.own != null ? "Own track" : "Original track (gets converted)")}\nClick = split here")),
			actionText: Tr.Act(target == null ? "ZIELEN" : "TEILEN"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.target = target;
		}

		public override AStateBehaviour OnUpdate(CommsRadioUtility utility)
		{
			PlacerSession.UpdateHit(utility.SignalOrigin, allowSnap: false);
			Vector3? pos = PlacerSession.GroundHit ?? PlacerSession.Hit;
			var t = pos.HasValue ? PlacerSession.FindTrackRef(pos.Value) : null;
			// Schnittpunkt als grünen Cursor zeigen
			if (t?.own != null && pos.HasValue && TrackSplitter.Nearest(t.own.ToAnchors(), pos.Value, out _, out _, out Vector3 m)) PlacerSession.ShowCursorAt(m, true);
			else if (t?.vanilla != null && pos.HasValue && NearestOnRail(t.vanilla, pos.Value, out Vector3 mv)) PlacerSession.ShowCursorAt(mv, true);
			if (t != null && t.Same(target) || t == null && target == null) return this;
			PlacerSession.HighlightTrackRef(t);
			return new TrackSplitState(t);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action != InputAction.Activate) return PlacerMenu.Return();
			Vector3? pos = PlacerSession.GroundHit ?? PlacerSession.Hit;
			if (target == null || !pos.HasValue) { utility.PlaySound(VanillaSoundCommsRadio.Cancel); return PlacerMenu.Return(); }
			PlacedTrack? own = target.own;
			if (own == null && target.vanilla != null)
			{
				string? err = TrackEditSession.ConvertVanilla(target.vanilla, out own);
				if (err != null || own == null) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return new TrackSplitState(null, err); }
			}
			if (own == null) return this;
			bool ok = TrackSplitter.Split(own, pos.Value, out string error);
			utility.PlaySound(ok ? VanillaSoundCommsRadio.Confirm : VanillaSoundCommsRadio.Warning);
			PlacerSession.ShowHighlight(null);
			return new TrackSplitState(null, ok ? Tr.T("Geteilt", "Split") : ConfirmState.Trim(error));
		}

		/// <summary>Nächster Punkt auf einem Originalgleis (Punkt-Set liegt in statischen Koordinaten).</summary>
		private static bool NearestOnRail(RailTrack rail, Vector3 at, out Vector3 point)
		{
			point = at;
			var pts = rail.GetKinkedPointSet()?.points;
			if (pts == null || pts.Length == 0) return false;
			float best = float.MaxValue;
			foreach (var p in pts)
			{
				Vector3 q = (Vector3)p.position;
				float d = new Vector2(q.x - at.x, q.z - at.z).sqrMagnitude;
				if (d < best) { best = d; point = q; }
			}
			return true;
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not TrackSplitState) PlacerSession.ShowHighlight(null);
			PlacerSession.HideCursor();
		}
	}
	// ======================================================================
	// Brücken (Viadukt): eigene Spline mit Punkt A, Punkt B, Höhe A, Höhe B, Bogen – dieselben Schritte wie beim
	// Gleisverlegen, gebaut wird aber ein Viadukt aus Bogenfeldern (BridgeBuilder). Darauf dann normal ein Gleis legen.
	// ======================================================================

	internal static class BridgeSession
	{
		/// <summary>true = die Verlege-Schritte bauen eine Brücke statt eines Gleises.</summary>
		public static bool Active;

		public static bool Build(TrackDraft d, out string error)
		{
			var b = new PlacedBridge
			{
				a = PlacedTrack.FromVec(d.Start),
				b = PlacedTrack.FromVec(d.End),
				length = d.arc.length,
			};
			foreach (var an in d.arc.anchors)
				b.anchors.Add(new PlacedAnchor { p = PlacedTrack.FromVec(an.position), h1 = PlacedTrack.FromVec(an.handle1), h2 = PlacedTrack.FromVec(an.handle2) });
			LayoutStore.Layout.bridges.Add(b);
			LayoutStore.SaveQuiet();
			bool ok = BridgeBuilder.Build(b, out error);
			PlacerSession.ClearEdit();
			return ok;
		}
	}

	internal sealed class BridgeRemoveState : AStateBehaviour
	{
		private readonly PlacedBridge? target;

		public BridgeRemoveState(PlacedBridge? target, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Brücke entfernen", "Remove bridge"),
			contentText: (message != null ? message + "\n" : "") + (target == null ? Tr.T("Laser auf eine eigene Brücke\nMausrad = Menü", "Aim at an own bridge\nWheel = menu")
				: Tr.T($"Viadukt {Fmt.M(target.length, 0)} m\nKlick = entfernen", $"Viaduct {Fmt.M(target.length, 0)} m\nClick = remove")),
			actionText: Tr.Act(target == null ? "ZIELEN" : "ENTFERNEN"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.target = target;
		}

		public override AStateBehaviour OnUpdate(CommsRadioUtility utility)
		{
			PlacerSession.UpdateHit(utility.SignalOrigin, allowSnap: false);
			Vector3? pos = PlacerSession.GroundHit ?? PlacerSession.Hit;
			var b = pos.HasValue ? BridgeBuilder.FindNear(pos.Value, 8f) : null;
			if (b == target) return this;
			if (b != null) PlacerSession.HighlightOutline(ArcBuilder.Sample(b.ToAnchors(), 2f)); else PlacerSession.ShowHighlight(null);
			return new BridgeRemoveState(b);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action != InputAction.Activate) return PlacerMenu.Return();
			if (target == null) { utility.PlaySound(VanillaSoundCommsRadio.Cancel); return PlacerMenu.Return(); }
			BridgeBuilder.Remove(target.id);
			LayoutStore.Layout.bridges.Remove(target);
			LayoutStore.SaveQuiet();
			PlacerSession.ShowHighlight(null);
			utility.PlaySound(VanillaSoundCommsRadio.Confirm);
			return new BridgeRemoveState(null, Tr.T("Entfernt", "Removed"));
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not BridgeRemoveState) PlacerSession.ShowHighlight(null);
			PlacerSession.HideCursor();
		}
	}
	/// <summary>Doppelgleis: Gleisabstand (Mitte–Mitte) und Seite des zweiten Gleises, dann weiter zum Alter.</summary>
	internal sealed class DoubleSetupState : AStateBehaviour
	{
		private static readonly string[] Options = { "ABSTAND −", "ABSTAND +", "SEITE", "WEITER" };
		public const int Continue = 3;
		private readonly TrackStyle style;
		private readonly bool cover;
		private readonly int sel;

		public DoubleSetupState(TrackStyle style, bool cover, int sel) : base(new CommsRadioState(
			titleText: Tr.T("Doppelgleis", "Double track"),
			contentText: Tr.T($"Abstand {Fmt.M(ParallelTrack.Distance, 2)} m (Mitte–Mitte)\nZweites Gleis {(ParallelTrack.LayMode == 2 ? "links" : "rechts")}\nMausrad = Auswahl",
				$"Spacing {Fmt.M(ParallelTrack.Distance, 2)} m (centre–centre)\nSecond track on the {(ParallelTrack.LayMode == 2 ? "left" : "right")}\nWheel = select"),
			actionText: Tr.Act(Options[sel] == "SEITE" ? (ParallelTrack.LayMode == 2 ? "SEITE: LINKS" : "SEITE: RECHTS") : Options[sel]),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.style = style; this.cover = cover; this.sel = sel;
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up) return new DoubleSetupState(style, cover, (sel + Options.Length - 1) % Options.Length);
			if (action == InputAction.Down) return new DoubleSetupState(style, cover, (sel + 1) % Options.Length);
			float step = Mathf.Min(5f, PlacerSession.NextStep() * 25f); // normal 0,25 m · Shift 2,5 m
			switch (sel)
			{
				case 0: ParallelTrack.Distance = Mathf.Max(ParallelTrack.MinDistance, Mathf.Round((ParallelTrack.Distance - step) * 100f) / 100f); break;
				case 1: ParallelTrack.Distance = Mathf.Min(ParallelTrack.MaxDistance, Mathf.Round((ParallelTrack.Distance + step) * 100f) / 100f); break;
				case 2: ParallelTrack.LayMode = ParallelTrack.LayMode == 2 ? 1 : 2; break;
				default:
					utility.PlaySound(VanillaSoundCommsRadio.Confirm);
					return new TrackAgeState(style, cover, 0);
			}
			utility.PlaySound(VanillaSoundCommsRadio.Confirm);
			return new DoubleSetupState(style, cover, sel);
		}
	}
}

namespace TrackPlacer.Radio
{
	/// <summary>
	/// Gleise zusammenfügen: aneinander gesnappte eigene Gleise zu einem Gleis vereinen. Die Geometrie (Lage, Höhen,
	/// Bögen) jedes Teils bleibt exakt erhalten – die Ankerketten werden nur aneinandergehängt.
	/// Gleistyp/Textur und Überhöhung kommen vom ersten Gleis; das erste Gleis behält seine ID.
	/// </summary>
	internal static class TrackMerger
	{
		private const float JoinTolerance = 0.25f;

		private static List<Anchor> Reversed(List<Anchor> an)
		{
			var r = new List<Anchor>(an.Count);
			for (int i = an.Count - 1; i >= 0; i--) r.Add(new Anchor { position = an[i].position, handle1 = an[i].handle2, handle2 = an[i].handle1 });
			return r;
		}

		/// <summary>Kette aus den Teilen (in Auswahlreihenfolge). Null + Grund, wenn ein Teil nicht anschließt.</summary>
		public static List<Anchor>? Chain(List<PlacedTrack> parts, out string error)
		{
			error = "";
			if (parts.Count == 0) { error = "?"; return null; }
			var chain = new List<Anchor>(parts[0].ToAnchors());
			for (int k = 1; k < parts.Count; k++)
			{
				var next = parts[k].ToAnchors();
				if (!Attach(chain, next, out error)) return null;
			}
			return chain;
		}

		/// <summary>Hängt next vorne oder hinten an die Kette (gedreht, falls nötig).</summary>
		public static bool Attach(List<Anchor> chain, List<Anchor> next, out string error)
		{
			error = "";
			if (next.Count < 2) { error = Tr.T("Gleis nicht lesbar", "Track not readable"); return false; }
			Vector3 cs = chain[0].position, ce = chain[chain.Count - 1].position;
			Vector3 ns = next[0].position, ne = next[next.Count - 1].position;
			float d1 = Vector3.Distance(ce, ns), d2 = Vector3.Distance(ce, ne), d3 = Vector3.Distance(cs, ne), d4 = Vector3.Distance(cs, ns);
			float best = Mathf.Min(Mathf.Min(d1, d2), Mathf.Min(d3, d4));
			if (best > JoinTolerance) { error = Tr.T("Nicht an das Ende der Kette gesnappt", "Not snapped to an end of the chain"); return false; }
			if (best == d1 || best == d2)
			{
				// hinten anhängen: next muss mit seinem Anfang am Kettenende liegen
				var n = best == d1 ? next : Reversed(next);
				var last = chain[chain.Count - 1];
				last.handle2 = n[0].handle2; // Stoßpunkt: Einlauf vom Kettenende, Auslauf vom neuen Teil
				chain[chain.Count - 1] = last;
				for (int i = 1; i < n.Count; i++) chain.Add(n[i]);
			}
			else
			{
				// vorne anhängen: next muss mit seinem Ende am Kettenanfang liegen
				var n = best == d3 ? next : Reversed(next);
				var first = chain[0];
				first.handle1 = n[n.Count - 1].handle1;
				chain[0] = first;
				chain.InsertRange(0, n.GetRange(0, n.Count - 1));
			}
			return true;
		}

		/// <summary>Prüft, ob ein Gleis an die Kette angehängt werden kann (ohne zu ändern).</summary>
		public static bool CanAttach(List<PlacedTrack> parts, PlacedTrack t, out string error)
		{
			error = "";
			if (parts.Exists(p => p.id == t.id)) { error = Tr.T("Schon in der Auswahl", "Already selected"); return false; }
			var chain = Chain(parts, out error);
			if (chain == null) return false;
			return Attach(chain, t.ToAnchors(), out error);
		}

		public static bool Merge(List<PlacedTrack> parts, out string error)
		{
			error = "";
			if (parts.Count < 2) { error = Tr.T("Mindestens zwei Gleise wählen", "Select at least two tracks"); return false; }
			var chain = Chain(parts, out error);
			if (chain == null) return false;

			// Bahnhofs-IDs: höchstens eine
			var ids = parts.Where(p => !string.IsNullOrEmpty(p.yardId)).Select(p => $"{p.yardId}-{p.subYard}-{p.number}-{p.trackType}").Distinct().ToList();
			if (ids.Count > 1) { error = Tr.T("Mehrere verschiedene Gleis-IDs – erst angleichen/löschen", "Several different track IDs – unify/remove first"); return false; }
			var overlays = parts.Select(p => p.overlay ?? "").Distinct().ToList();
			if (overlays.Count > 1) { error = Tr.T("Unterschiedliche Abdeckung (z. B. Bahnübergang) – erst angleichen", "Different covers (e.g. crossing) – unify first"); return false; }
			foreach (var p in parts)
				if (TrackBuilder.Built.TryGetValue(p.id, out var rt) && rt != null && TrackBuilder.HasVehicles(rt))
				{ error = Tr.T("Fahrzeug auf einem der Gleise", "Vehicle on one of the tracks"); return false; }

			var main = parts[0];
			var idPart = parts.FirstOrDefault(p => !string.IsNullOrEmpty(p.yardId));
			var partIds = new HashSet<string>(parts.Select(p => p.id));
			var machines = LayoutStore.Layout.machines.Where(x => partIds.Contains(x.trackId)).ToList();

			foreach (var p in parts)
				if (!TrackBuilder.Remove(p.id, out error)) { PlacerSession.RebuildSaved(); return false; }

			// Gemeinsame Werte: Textur + Überhöhung vom ersten; Gelände/Vegetation, wenn ein Teil es hatte (größte Werte)
			if (idPart != null && idPart != main)
			{ main.yardId = idPart.yardId; main.subYard = idPart.subYard; main.number = idPart.number; main.trackType = idPart.trackType; }
			main.clearVegetation = parts.Any(p => p.clearVegetation);
			var terr = parts.Where(p => p.terrain).ToList();
			if (terr.Count > 0)
			{
				main.terrain = true;
				main.terrainWidth = terr.Max(p => p.terrainWidth);
				main.terrainSlope = terr.Max(p => p.terrainSlope);
				main.terrainMaxHeight = terr.Max(p => p.terrainMaxHeight);
			}
			main.overlayWidth = parts.Max(p => p.overlayWidth);
			TrackSplitter.SetShape(main, chain);
			main.bump = 0f; main.handle = 0f;
			foreach (var p in parts.Skip(1)) LayoutStore.Layout.tracks.Remove(p);
			LayoutStore.SaveQuiet();

			bool ok = TrackBuilder.Build(main, out string e1);
			if (ok && !string.IsNullOrEmpty(main.yardId)) StationLink.Apply(main, out _);
			foreach (var mm in machines) { mm.trackId = main.id; MachineBuilder.Remove(mm.id); MachineBuilder.Build(mm, out _); }
			if (main.terrain) TerrainShaper.MarkDirty();
			PlacerSession.RebuildSaved();
			Main.Log($"{parts.Count} Gleise zu {main.id} zusammengefügt: {main.length:F0} m");
			error = ok ? "" : e1;
			return ok;
		}
	}

	/// <summary>Gleise zusammenfügen: erstes Gleis wählen, angesnappte weitere hinzufügen, dann anwenden.
	/// Mausrad = HINZUFÜGEN / ANWENDEN / ABBRECHEN, Klick = ausführen.</summary>
	internal sealed class TrackMergeState : AStateBehaviour
	{
		private static readonly string[] Modes = { "HINZUFÜGEN", "ANWENDEN", "ABBRECHEN" };
		private readonly List<PlacedTrack> parts;
		private readonly TrackRef? hover;
		private readonly int mode;

		public TrackMergeState(List<PlacedTrack>? parts = null, TrackRef? hover = null, int mode = 0, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Gleise zusammenfügen", "Merge tracks"),
			contentText: (message != null ? message + "\n" : "") + Text(parts ?? new List<PlacedTrack>(), hover, mode),
			actionText: ActionLabel(mode, hover),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.parts = parts ?? new List<PlacedTrack>();
			this.hover = hover;
			this.mode = mode;
		}

		private static string ActionLabel(int mode, TrackRef? hover) => Modes[mode] switch
		{
			"ANWENDEN" => Tr.T("ANWENDEN", "APPLY"),
			"ABBRECHEN" => Tr.T("ABBRECHEN", "CANCEL"),
			_ => hover == null ? Tr.T("ZIELEN", "AIM") : Tr.T("HINZUFÜGEN", "ADD"),
		};

		// Eigene grüne Markierung für die gewählte Kette (neben der normalen Markierung des Ziels)
		private static TrackPlacer.Preview.TrackPreview? s_chain;
		private static void ChainPreview(List<Anchor>? chain)
		{
			if (chain == null || chain.Count < 2) { if (s_chain != null) s_chain.Clear(); return; }
			if (s_chain == null) s_chain = TrackPlacer.Preview.TrackPreview.Create("Markierung Kette", PlacerSession.ColorSnap, 0.16f);
			s_chain.SetAnchors(chain);
		}

		private static string Text(List<PlacedTrack> parts, TrackRef? hover, int mode)
		{
			float len = parts.Sum(p => p.length);
			string sel = parts.Count == 0 ? Tr.T("Erstes Gleis anzielen", "Aim at the first track")
				: Tr.T($"{parts.Count} Gleis(e), {Fmt.M(len, 0)} m gewählt", $"{parts.Count} track(s), {Fmt.M(len, 0)} m selected");
			string h = "";
			if (Modes[mode] == "HINZUFÜGEN" && hover != null)
			{
				if (hover.own != null)
					h = parts.Count == 0 || TrackMerger.CanAttach(parts, hover.own, out _)
						? Tr.T($"\nZiel: {Fmt.M(hover.own.length, 0)} m – Klick = hinzufügen", $"\nTarget: {Fmt.M(hover.own.length, 0)} m – click = add")
						: Tr.T("\nZiel schließt nicht an", "\nTarget does not connect");
				else h = Tr.T("\nOriginalgleis – wird beim Hinzufügen umgewandelt", "\nOriginal track – converted when added");
			}
			return sel + h + Tr.T("\nMausrad = Hinzufügen/Anwenden/Abbrechen", "\nWheel = add/apply/cancel");
		}

		private void Show()
		{
			// Auswahl als Kette markieren, Ziel zusätzlich
			var chain = parts.Count > 0 ? TrackMerger.Chain(parts, out _) : null;
			if (hover != null && Modes[mode] == "HINZUFÜGEN") PlacerSession.HighlightTrackRef(hover); else PlacerSession.HighlightTrack(null);
			ChainPreview(chain);
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous) => Show();

		public override AStateBehaviour OnUpdate(CommsRadioUtility utility)
		{
			if (Modes[mode] != "HINZUFÜGEN") return this;
			PlacerSession.UpdateHit(utility.SignalOrigin, allowSnap: false);
			Vector3? pos = PlacerSession.GroundHit ?? PlacerSession.Hit;
			var t = pos.HasValue ? PlacerSession.FindTrackRef(pos.Value) : null;
			if (t != null && t.own != null && parts.Exists(p => p.id == t.own.id)) t = null; // schon gewählt
			if (t != null && t.Same(hover) || t == null && hover == null) return this;
			return new TrackMergeState(parts, t, mode);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up) return new TrackMergeState(parts, null, (mode + Modes.Length - 1) % Modes.Length);
			if (action == InputAction.Down) return new TrackMergeState(parts, null, (mode + 1) % Modes.Length);
			switch (Modes[mode])
			{
				case "ABBRECHEN":
					PlacerSession.ShowHighlight(null);
					utility.PlaySound(VanillaSoundCommsRadio.Cancel);
					return PlacerMenu.Return();
				case "ANWENDEN":
				{
					bool ok = TrackMerger.Merge(parts, out string err);
					utility.PlaySound(ok ? VanillaSoundCommsRadio.Confirm : VanillaSoundCommsRadio.Warning);
					PlacerSession.ShowHighlight(null);
					return ok ? new TrackMergeState(null, null, 0, Tr.T("Zusammengefügt", "Merged")) : new TrackMergeState(parts, null, 1, ConfirmState.Trim(err));
				}
				default:
				{
					if (hover == null) { utility.PlaySound(VanillaSoundCommsRadio.Cancel); return this; }
					PlacedTrack? own = hover.own;
					if (own == null && hover.vanilla != null)
					{
						// Originalgleis erst prüfen (Anschluss), dann umwandeln
						string? err = TrackEditSession.ConvertVanilla(hover.vanilla, out own);
						if (err != null || own == null) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return new TrackMergeState(parts, null, 0, err); }
					}
					if (own == null) return this;
					if (parts.Count > 0 && !TrackMerger.CanAttach(parts, own, out string why))
					{ utility.PlaySound(VanillaSoundCommsRadio.Warning); return new TrackMergeState(parts, null, 0, why); }
					var list = new List<PlacedTrack>(parts) { own };
					utility.PlaySound(VanillaSoundCommsRadio.Confirm);
					return new TrackMergeState(list, null, 0);
				}
			}
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not TrackMergeState) { PlacerSession.ShowHighlight(null); ChainPreview(null); }
		}
	}
}
