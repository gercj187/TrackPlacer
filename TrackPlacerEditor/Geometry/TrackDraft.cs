using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace TrackPlacer.Geometry
{
	/// <summary>
	/// Ein Gleis in Bearbeitung. Je nachdem, welche Enden eingerastet sind, bedeutet das Mausrad etwas anderes:
	///  - Frei:        A und B fest, Mausrad = Pfeilhöhe (Kreisbogen durch A und B)
	///  - Tangente A:  A eingerastet, Richtung fest. Mausrad = Krümmung, Länge bleibt, B wandert mit
	///  - Tangente B:  wie oben, nur vom Ende B aus gerechnet
	///  - Beide:       A und B eingerastet. Mausrad = Handle-Länge (Übergangsbogen / S-Kurve)
	/// Unveränderlich: jede Mausrad-Raste erzeugt einen neuen Draft.
	/// </summary>
	internal sealed class TrackDraft
	{
		public enum Mode { Free, TangentA, TangentB, Both, Fixed }

		public readonly Mode mode;
		public readonly Vector3 a, b;          // b = angeklickter Punkt (bei Tangente: Ziel für die Länge)
		public readonly Vector2 dirA, dirB;    // Fahrtrichtung in A bzw. B (nur wenn eingerastet)
		public readonly float param;           // Pfeilhöhe | Krümmung | Handle-Faktor
		public readonly float length;          // nur Tangenten-Modi
		/// <summary>Steigung des Nachbargleises an eingerasteten Enden (dy/ds in Richtung A→B), sonst null.</summary>
		public readonly float? gradeA, gradeB;
		/// <summary>Kuppe (+) / Wanne (−) in der Gleismitte, in Metern.</summary>
		public readonly float bump;
		/// <summary>Überhöhung in mm (0 = keine). Wirkt erst beim Bau (Querneigung der Gleispunkte).</summary>
		public readonly float cantMm;
		/// <summary>Nur Mode.Fixed: die unveränderte Lage eines vorhandenen Gleises (beliebig viele Bögen).</summary>
		public readonly List<Anchor>? shape;
		public readonly ArcResult arc;

		private TrackDraft(Mode mode, Vector3 a, Vector3 b, Vector2 dirA, Vector2 dirB, float param, float length,
			float? gradeA = null, float? gradeB = null, float bump = 0f, float cantMm = 0f, List<Anchor>? shape = null)
		{
			this.mode = mode; this.a = a; this.b = b; this.dirA = dirA; this.dirB = dirB;
			this.param = param; this.length = length;
			this.gradeA = gradeA; this.gradeB = gradeB; this.bump = bump; this.cantMm = cantMm; this.shape = shape;
			arc = mode == Mode.Fixed ? ComputeFixed() : Compute();
			if (mode != Mode.Fixed && (gradeA.HasValue || gradeB.HasValue || Mathf.Abs(bump) > 0.001f)) Profile.Apply(arc, gradeA, gradeB, bump);
		}

		private TrackDraft With(float param) => new TrackDraft(mode, a, b, dirA, dirB, param, length, gradeA, gradeB, bump, cantMm, shape);
		public TrackDraft WithBump(float newBump) => new TrackDraft(mode, a, b, dirA, dirB, param, length, gradeA, gradeB, newBump, cantMm, shape);
		public TrackDraft WithCant(float newCant) => new TrackDraft(mode, a, b, dirA, dirB, param, length, gradeA, gradeB, bump, newCant, shape);

		/// <summary>
		/// Vorhandenes Gleis mit fester Lage (z. B. kilometerlanges Originalgleis mit mehreren Bögen): Lage und
		/// Höhenverlauf bleiben, nur Höhenänderungen an A/B (linear verteilt), Hügel/Wanne und Überhöhung kommen dazu.
		/// </summary>
		public static TrackDraft Fixed(List<Anchor> shape, Vector3 a, Vector3 b, float bump, float cantMm) =>
			new TrackDraft(Mode.Fixed, a, b, default, default, 0f, 0f, null, null, bump, cantMm, shape);

		private ArcResult ComputeFixed()
		{
			var r = new ArcResult();
			var src = shape!;
			int n = src.Count;
			if (n < 2) { r.anchors.AddRange(src); return r; }
			var s = new float[n];
			for (int i = 1; i < n; i++)
			{
				var pts = ArcBuilder.Sample(new List<Anchor> { src[i - 1], src[i] }, 2f);
				float len = 0f;
				for (int j = 1; j < pts.Count; j++) len += new Vector2(pts[j].x - pts[j - 1].x, pts[j].z - pts[j - 1].z).magnitude;
				s[i] = s[i - 1] + len;
			}
			float L = Mathf.Max(0.01f, s[n - 1]);
			float dA = a.y - src[0].position.y, dB = b.y - src[n - 1].position.y;
			for (int i = 0; i < n; i++)
			{
				float u = s[i] / L, w = 1f - u;
				float add = Mathf.Lerp(dA, dB, u) + bump * 16f * u * u * w * w;
				float slope = (dB - dA) / L + bump * 32f * u * w * (1f - 2f * u) / L;
				var an = src[i];
				an.position.y += add;
				an.handle1.y += -slope * new Vector2(an.handle1.x, an.handle1.z).magnitude;
				an.handle2.y += slope * new Vector2(an.handle2.x, an.handle2.z).magnitude;
				r.anchors.Add(an);
			}
			r.length = L;
			var sampled = ArcBuilder.Sample(r.anchors, 2f);
			float minR = ArcBuilder.MinRadius(sampled);
			r.radius = minR;
			r.gradePermille = (r.anchors[n - 1].position.y - r.anchors[0].position.y) / L * 1000f;
			return r;
		}
		/// <summary>Gespeicherten Bogen-Parameter übernehmen (Gleis nachträglich ändern). Nur Frei (Pfeilhöhe) und Übergang (Handle).</summary>
		public TrackDraft WithParam(float p) => mode == Mode.Free || mode == Mode.Both ? With(p) : this;

		/// <summary>Startet einen Draft. Liefert null, wenn die Geometrie unmöglich ist (z. B. B liegt hinter dem Gleisende).</summary>
		public static TrackDraft? Create(Vector3 a, Vector2? snapDirA, Vector3 b, Vector2? snapDirB,
			float? gradeA = null, float? gradeB = null, float bump = 0f, float cantMm = 0f)
		{
			if (snapDirA.HasValue && snapDirB.HasValue)
				return new TrackDraft(Mode.Both, a, b, snapDirA.Value, snapDirB.Value, 1f / 3f, 0f, gradeA, gradeB, bump, cantMm);

			if (snapDirA.HasValue)
			{
				if (!ArcBuilder.SolveTangentArc(a, snapDirA.Value, b, out float k, out float len)) return null;
				return new TrackDraft(Mode.TangentA, a, b, snapDirA.Value, default, k, len, gradeA, gradeB, bump, cantMm);
			}

			if (snapDirB.HasValue)
			{
				// Vom Ende B rückwärts nach A rechnen
				Vector2 back = -snapDirB.Value;
				if (!ArcBuilder.SolveTangentArc(b, back, a, out float k, out float len)) return null;
				return new TrackDraft(Mode.TangentB, a, b, default, snapDirB.Value, k, len, gradeA, gradeB, bump, cantMm);
			}

			return new TrackDraft(Mode.Free, a, b, default, default, 0f, 0f, gradeA, gradeB, bump, cantMm);
		}

		private ArcResult Compute()
		{
			switch (mode)
			{
				case Mode.TangentA:
					return ArcBuilder.TangentArc(a, dirA, param, length, b.y);
				case Mode.TangentB:
					return ArcBuilder.Reverse(ArcBuilder.TangentArc(b, -dirB, param, length, a.y));
				case Mode.Both:
					return ArcBuilder.BetweenTangents(a, dirA, b, dirB, param);
				default:
					return ArcBuilder.Build(a, b, param);
			}
		}

		/// <summary>Eine Mausrad-Raste. step = Schrittweite in Metern (Pfeilhöhe-Äquivalent).</summary>
		public TrackDraft Scroll(float direction, float step)
		{
			switch (mode)
			{
				case Mode.Fixed:
					return this; // Lage bleibt wie beim Original
				case Mode.TangentA:
				case Mode.TangentB:
				{
					// Pfeilhöhe ≈ k·L²/8 → gleiches Gefühl wie im freien Modus
					float dk = 8f * step / Mathf.Max(1f, length * length);
					// Bei Tangente B wird rückwärts gerechnet, also Drehsinn umkehren (Mausrad hoch = links in Fahrtrichtung A→B)
					float k = param + (mode == Mode.TangentB ? -direction : direction) * dk;
					if (Mathf.Sign(k) != Mathf.Sign(param) && param != 0f) k = 0f;
					// Nicht mehr als ~160° drehen
					float kMax = 2.8f / Mathf.Max(1f, length);
					return With(Mathf.Clamp(k, -kMax, kMax));
				}
				case Mode.Both:
				{
					float f = Mathf.Clamp(param + direction * step * 0.2f, 0.05f, 0.9f); // 0,01 m ≙ 0,2 % Handle-Länge
					return With(f);
				}
				default:
				{
					float s = param + direction * step;
					if (Mathf.Sign(s) != Mathf.Sign(param) && param != 0f) s = 0f;
					return With(s);
				}
			}
		}

		public Vector3 Start => arc.anchors[0].position;
		public Vector3 End => arc.anchors[arc.anchors.Count - 1].position;

		public string Describe(float minRadius)
		{
			var de = De;
			string R(float r) => r.ToString("F0", de);
			string M(float v, int d = 1) => v.ToString("F" + d, de);

			string warn = !arc.IsStraight && arc.radius < minRadius ? " ZU ENG!" : "";
			string len = $"L {M(arc.length, 0)} m";

			switch (mode)
			{
				case Mode.Fixed:
					return Tr.T($"Lage wie vorhanden (fest)\nmin. R {(float.IsInfinity(arc.radius) ? "∞" : R(arc.radius))} m  {len}", $"Shape as existing (fixed)\nmin. R {(float.IsInfinity(arc.radius) ? "∞" : R(arc.radius))} m  {len}");
				case Mode.Both:
					return $"Übergang, min. R {(float.IsInfinity(arc.radius) ? "∞" : R(arc.radius))} m{warn}\nHandle {M(param * 100f, 0)} %  {len}";
				case Mode.TangentA:
				case Mode.TangentB:
					if (arc.IsStraight) return $"Gerade (eingerastet)\n{len}";
					return $"R {R(arc.radius)} m {(param > 0 ^ mode == Mode.TangentB ? "links" : "rechts")}{warn}\n{len}  Winkel {M(arc.angleDeg)}°";
				default:
					if (arc.IsStraight) return $"Gerade  {M(arc.length)} m\nMausrad = biegen";
					return $"R {R(arc.radius)} m {(arc.sagitta > 0 ? "links" : "rechts")}{warn}\nPfeil {M(Mathf.Abs(arc.sagitta), 2)} m  {len}";
			}
		}

		public bool IsTight(float minRadius) => !arc.IsStraight && arc.radius < minRadius;

		private static CultureInfo? s_de;
		private static CultureInfo De
		{
			get
			{
				if (s_de != null) return s_de;
				try { s_de = CultureInfo.GetCultureInfo("de-DE"); } catch { s_de = CultureInfo.InvariantCulture; }
				return s_de;
			}
		}
	}
}
