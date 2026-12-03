using System.Collections.Generic;
using DV.PointSet;
using TrackPlacer.Data;
using UnityEngine;

namespace TrackPlacer.World
{
	/// <summary>
	/// Gleisüberhöhung: Querneigung der Gleispunkte im Bogen (wie die Verformungen von Track Maintenance – der
	/// „Oben“-Vektor jedes Punkts wird um die Fahrtrichtung gedreht, Wagen und Gleis-Meshes folgen ihm).
	/// Gedreht wird um die bogeninnere Schiene: die Gleismitte wird um die halbe Überhöhung angehoben.
	/// An freien Enden und an Anschlüssen ohne Überhöhung läuft eine Überhöhungsrampe (≈ 1:400, mind. 10 m).
	/// Schließt ein eigenes überhöhtes Gleis an, entfällt die Rampe an diesem Ende (durchgehende Überhöhung).
	/// Die Überhöhung ist im ganzen Bogen gleich (Richtung = Gesamtdrehung des Gleises), Geraden bleiben eben.
	/// </summary>
	internal static class CantBuilder
	{
		/// <summary>Abstand der Schienenmitten (Normalspur ≈ 1500 mm), Bezug für den Neigungswinkel.</summary>
		public const float RailBase = 1.5f;
		public const float MaxCantMm = 209f; // ≈ 8° Neigung (sin 8° · 1500 mm)

		/// <summary>Pro Gleis die angebrachte Anhebung je Punkt – zum Rückgängigmachen (origin-shift-sicher, da relativ).</summary>
		private static readonly Dictionary<RailTrack, float[]> s_lift = new Dictionary<RailTrack, float[]>();

		public static void OnWorldUnloaded() => s_lift.Clear();
		public static void Forget(RailTrack track) => s_lift.Remove(track);

		/// <summary>Rampenlänge für eine Überhöhung (Anzeige im Funkgerät).</summary>
		public static float RampLength(float cantMm, float trackLength) => Mathf.Min(Mathf.Max(10f, cantMm * 0.4f), trackLength * 0.45f);

		/// <summary>Ausgleichsgeschwindigkeit (km/h), bei der die Überhöhung die Fliehkraft aufhebt: u = 11,8 · v² / R.</summary>
		public static float BalanceSpeed(float cantMm, float radius) => radius > 1f && cantMm > 0f ? Mathf.Sqrt(cantMm * radius / 11.8f) : 0f;

		/// <summary>Überhöhung (neu) anbringen bzw. entfernen. Liefert true, wenn sich Punkte geändert haben.</summary>
		public static bool Apply(PlacedTrack placed, RailTrack track)
		{
			EquiPointSet ps = track.GetKinkedPointSet();
			if (ps?.points == null || ps.points.Length < 3) return false;
			var pts = ps.points;
			int n = pts.Length;

			bool changed = Undo(track, ps);
			if (placed.cantMm < 0.5f) { if (changed) ps.RecalculateSpans(); return changed; }

			// Pro Punkt die „natürliche“ Überhöhung (vorzeichenbehaftet, mm): Richtung und Stärke aus der geglätteten
			// örtlichen Krümmung (±20 m), eingestellter Wert im engsten Bogen. Geraden 0.
			var pos = new Vector3[n];
			var fwd = new Vector3[n];
			for (int i = 0; i < n; i++) { pos[i] = (Vector3)pts[i].position; fwd[i] = pts[i].forward; }
			var c = Natural(pos, fwd, placed.cantMm);

			// Übergang an den Enden: Stoßwert J. Mit überhöhtem Nachbarn = Mittel beider natürlicher Werte am Stoß –
			// beide Gleise rechnen denselben Wert aus, die Neigung geht also lückenlos über (auch Gegenbogen: dann
			// läuft sie über 0). Freies Ende bzw. Nachbar ohne Überhöhung: 0 (Überhöhungsrampe).
			float? nA = NeighborNatural(track, true), nB = NeighborNatural(track, false);
			float jA = nA.HasValue ? (c[0] + nA.Value) * 0.5f : 0f;
			float jB = nB.HasValue ? (c[n - 1] + nB.Value) * 0.5f : 0f;
			var s = new float[n];
			for (int i = 1; i < n; i++) s[i] = s[i - 1] + new Vector2(pos[i].x - pos[i - 1].x, pos[i].z - pos[i - 1].z).magnitude;
			float L = Mathf.Max(0.01f, s[n - 1]);
			float ramp = RampLength(placed.cantMm, L);

			var lift = new float[n];
			bool any = false;
			for (int i = 0; i < n; i++)
			{
				float fa = 1f - Smooth(s[i] / ramp), fb = 1f - Smooth((L - s[i]) / ramp);
				float v = c[i] + (jA - c[0]) * fa + (jB - c[n - 1]) * fb; // mm, + = Linksneigung
				v = Mathf.Clamp(v, -MaxCantMm, MaxCantMm);
				if (Mathf.Abs(v) > 0.5f) any = true;
				float h = Mathf.Abs(v) / 1000f;
				float a = Mathf.Asin(Mathf.Clamp(h / RailBase, 0f, 0.15f)) * Mathf.Sign(v);
				Vector3 f = fwd[i].normalized;
				Vector3 up0 = (Vector3.up - f * Vector3.Dot(Vector3.up, f)).normalized;
				Vector3 right = Vector3.Cross(up0, f).normalized;
				// Linksneigung: „oben“ kippt nach links (−right); Drehpunkt bogeninnere Schiene → Mitte um h/2 anheben
				pts[i].up = (up0 * Mathf.Cos(a) - right * Mathf.Sin(a)).normalized;
				lift[i] = h * 0.5f;
				pts[i].position = pts[i].position + new Vector3d(Vector3.up * lift[i]);
			}
			if (!any) Main.Log($"Überhöhung {track.name}: Gleis praktisch gerade, keine Neigung");
			ps.RecalculateSpans();
			s_lift[track] = lift;
			return true;
		}

		/// <summary>Hat dieses Gleis eine angebrachte Überhöhung?</summary>
		public static bool IsCanted(RailTrack track) => s_lift.ContainsKey(track);

		/// <summary>
		/// Schwellen mitneigen: Der Mesh-Generator legt die Schwellen auf ein eigenes, neu abgetastetes Punkt-Set, das
		/// die „Oben“-Richtung nicht übernimmt. Für jeden Schwellenpunkt die Neigung des nächsten Gleispunkts kopieren.
		/// </summary>
		public static void CopyUp(RailTrack track, EquiPointSet source, EquiPointSet sleepers)
		{
			if (!s_lift.ContainsKey(track) || source?.points == null || sleepers?.points == null) return;
			var src = source.points;
			int k = 0;
			for (int j = 0; j < sleepers.points.Length; j++)
			{
				Vector3 p = (Vector3)sleepers.points[j].position;
				// Quellpunkte laufen in derselben Richtung: Zeiger nur vorwärts schieben
				while (k + 1 < src.Length && ((Vector3)src[k + 1].position - p).sqrMagnitude <= ((Vector3)src[k].position - p).sqrMagnitude) k++;
				int k2 = Mathf.Min(k + 1, src.Length - 1);
				Vector3 a = (Vector3)src[k].position, b = (Vector3)src[k2].position;
				float seg = (b - a).sqrMagnitude;
				float t = seg > 1e-6f ? Mathf.Clamp01(Vector3.Dot(p - a, b - a) / seg) : 0f;
				sleepers.points[j].up = Vector3.Slerp(src[k].up, src[k2].up, t).normalized;
			}
		}

		/// <summary>
		/// Vorschau der Überhöhung: Linien beider Schienen (statisch) zu einer Mittellinie – die äußere Schiene liegt
		/// um die Überhöhung höher, mit Rampen an den Enden. Leer bei Geraden oder ohne Überhöhung.
		/// </summary>
		public static void PreviewRails(List<Vector3> pts, List<Vector3> tangents, float cantMm, List<Vector3> left, List<Vector3> right)
		{
			left.Clear(); right.Clear();
			int n = pts.Count;
			if (cantMm < 0.5f || n < 3 || tangents.Count != n) return;
			var w = new float[n];
			var sign = new float[n];
			if (!Weights(pts.ToArray(), tangents.ToArray(), cantMm, false, false, w, sign)) return;
			float h = Mathf.Min(cantMm, MaxCantMm) / 1000f;
			for (int i = 0; i < n; i++)
			{
				Vector3 t = tangents[i];
				Vector3 r = new Vector3(t.z, 0f, -t.x).normalized;
				Vector3 lp = pts[i] - r * (RailBase * 0.5f), rp = pts[i] + r * (RailBase * 0.5f);
				// Linksbogen (sign > 0): rechte Schiene außen → höher
				if (sign[i] > 0f) rp.y += h * w[i]; else lp.y += h * w[i];
				left.Add(lp); right.Add(rp);
			}
		}

		/// <summary>Krümmung, unterhalb der ein Abschnitt als Gerade gilt (R > 6000 m).</summary>
		private const float StraightK = 1f / 6000f;
		/// <summary>Glättungsfenster der Krümmung (±m).</summary>
		private const float Window = 20f;

		/// <summary>
		/// Gewicht (0…1) und Bogenrichtung (+1 links, −1 rechts) der Überhöhung je Punkt. Liefert false, wenn das
		/// Gleis praktisch gerade ist.
		/// </summary>
		internal static bool Weights(Vector3[] pos, Vector3[] fwd, float cantMm, bool fullA, bool fullB, float[] w, float[] sign)
		{
			int n = pos.Length;
			var s = new float[n];
			for (int i = 1; i < n; i++) s[i] = s[i - 1] + new Vector2(pos[i].x - pos[i - 1].x, pos[i].z - pos[i - 1].z).magnitude;
			float L = s[n - 1];
			if (L < 1f) return false;

			// Fahrtrichtung als fortlaufender Winkel (ohne Sprung bei ±180°); links drehen = Winkel nimmt zu
			var th = new float[n];
			for (int i = 0; i < n; i++)
			{
				float a = Mathf.Atan2(fwd[i].z, fwd[i].x);
				if (i > 0) { float d = Mathf.DeltaAngle(th[i - 1] * Mathf.Rad2Deg, a * Mathf.Rad2Deg) * Mathf.Deg2Rad; a = th[i - 1] + d; }
				th[i] = a;
			}
			// Krümmung über ±Window: Richtungsänderung / Weg
			var k = new float[n];
			int j0 = 0, j1 = 0;
			for (int i = 0; i < n; i++)
			{
				while (j0 < i && s[i] - s[j0] > Window) j0++;
				if (j1 < i) j1 = i;
				while (j1 + 1 < n && s[j1 + 1] - s[i] <= Window) j1++;
				float ds = s[j1] - s[j0];
				k[i] = ds > 0.5f ? (th[j1] - th[j0]) / ds : 0f;
			}
			// zweite Glättung (gleitender Mittelwert ±Window) gegen Restrauschen
			var ks = new float[n];
			double sum = 0; int a0 = 0, a1 = -1;
			for (int i = 0; i < n; i++)
			{
				while (a1 + 1 < n && s[a1 + 1] - s[i] <= Window) { a1++; sum += k[a1]; }
				while (s[i] - s[a0] > Window) { sum -= k[a0]; a0++; }
				ks[i] = (float)(sum / Mathf.Max(1, a1 - a0 + 1));
			}
			float kMax = 0f;
			for (int i = 0; i < n; i++) kMax = Mathf.Max(kMax, Mathf.Abs(ks[i]));
			if (kMax < StraightK) return false;

			float ramp = RampLength(cantMm, L);
			for (int i = 0; i < n; i++)
			{
				float ak = Mathf.Abs(ks[i]);
				// Stärke ∝ Krümmung; sehr flache Abschnitte weich gegen 0
				float wc = ak / kMax * Smooth(ak / StraightK - 0.5f);
				float wA = fullA ? 1f : Smooth(s[i] / ramp);
				float wB = fullB ? 1f : Smooth((L - s[i]) / ramp);
				w[i] = wc * Mathf.Min(wA, wB);
				sign[i] = ks[i] >= 0f ? 1f : -1f;
			}
			return true;
		}

		/// <summary>Angebrachte Überhöhung entfernen (Punkte zurück auf Normallage, „oben“ senkrecht zur Fahrtrichtung).</summary>
		private static bool Undo(RailTrack track, EquiPointSet ps)
		{
			if (!s_lift.TryGetValue(track, out var lift)) return false;
			var pts = ps.points;
			for (int i = 0; i < pts.Length && i < lift.Length; i++)
			{
				pts[i].position = pts[i].position + new Vector3d(Vector3.down * lift[i]);
				Vector3 fwd = ((Vector3)pts[i].forward).normalized;
				pts[i].up = (Vector3.up - fwd * Vector3.Dot(Vector3.up, fwd)).normalized;
			}
			s_lift.Remove(track);
			return true;
		}

		private static float Smooth(float x) => x <= 0f ? 0f : x >= 1f ? 1f : x * x * (3f - 2f * x);

		/// <summary>Natürliche Überhöhung je Punkt (mm, + = Linksneigung) ohne Rampen.</summary>
		private static float[] Natural(Vector3[] pos, Vector3[] fwd, float cantMm)
		{
			int n = pos.Length;
			var c = new float[n];
			if (cantMm < 0.5f) return c;
			var w = new float[n];
			var sign = new float[n];
			if (!Weights(pos, fwd, cantMm, true, true, w, sign)) return c;
			float mm = Mathf.Min(cantMm, MaxCantMm);
			for (int i = 0; i < n; i++) c[i] = mm * w[i] * sign[i];
			return c;
		}

		/// <summary>
		/// Natürliche Überhöhung des eigenen, überhöhten Nachbargleises an diesem Stoß – in UNSERER Fahrtrichtung
		/// (Vorzeichen gedreht, wenn der Nachbar entgegengesetzt verläuft). null = kein überhöhter Nachbar.
		/// </summary>
		private static float? NeighborNatural(RailTrack track, bool atStart)
		{
			var b = atStart ? track.inBranch : track.outBranch;
			var other = b?.track;
			if (other == null) return null;
			var p = TrackBuilder.PlacedOf(other);
			if (p == null || p.cantMm < 0.5f) return null;
			var ps = other.GetKinkedPointSet();
			if (ps?.points == null || ps.points.Length < 3) return null;
			int n = ps.points.Length;
			var pos = new Vector3[n];
			var fwd = new Vector3[n];
			for (int i = 0; i < n; i++) { pos[i] = (Vector3)ps.points[i].position; fwd[i] = ps.points[i].forward; }
			var c = Natural(pos, fwd, p.cantMm);
			float v = b!.first ? c[0] : c[n - 1];
			// Start↔Start oder Ende↔Ende: Gleise laufen gegeneinander → links/rechts vertauscht
			bool flip = atStart == b.first;
			return flip ? -v : v;
		}
	}
}
