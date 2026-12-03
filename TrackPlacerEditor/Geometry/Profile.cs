using System.Collections.Generic;
using UnityEngine;

namespace TrackPlacer.Geometry
{
	/// <summary>
	/// Höhenverlauf eines Gleises (Längsprofil). Die Lage (x/z) bleibt, nur y und die Handle-Höhen werden neu gesetzt:
	///   y(u) = Hermite(yA, yB, Steigung A, Steigung B) + Kuppe/Wanne · 16 u²(1−u)²
	/// u = horizontale Bogenlänge / Gesamtlänge. Die Hermite-Kurve trifft an eingerasteten Enden die Steigung des
	/// Nachbargleises (kein Knick), an freien Enden die mittlere Steigung (dann ist sie eine Gerade). Der Kuppen-Anteil
	/// hat an beiden Enden die Steigung 0, ändert also die Anschluss-Steigungen nicht.
	/// Damit der Verlauf auch auf langen Geraden (nur zwei Anker) darstellbar ist, wird in Stücke von höchstens
	/// maxPiece Metern unterteilt (exakte Bezier-Teilung, die Lage ändert sich dadurch nicht).
	/// </summary>
	public static class Profile
	{
		public const float MaxPiece = 8f;

		/// <param name="gradeA">Steigung in A in Fahrtrichtung A→B (dy/ds), null = mittlere Steigung.</param>
		/// <param name="gradeB">Steigung in B in Fahrtrichtung A→B, null = mittlere Steigung.</param>
		/// <param name="bump">Höhe der Kuppe (+) bzw. Tiefe der Wanne (−) in der Mitte, in Metern.</param>
		public static void Apply(ArcResult arc, float? gradeA, float? gradeB, float bump)
		{
			var an = arc.anchors;
			if (an.Count < 2) return;
			float ya = an[0].position.y, yb = an[an.Count - 1].position.y;

			var pieces = Subdivide(an);
			// horizontale Bogenlänge je Anker
			var s = new float[pieces.Count];
			for (int i = 1; i < pieces.Count; i++) s[i] = s[i - 1] + HorizontalLength(pieces[i - 1], pieces[i]);
			float L = s[pieces.Count - 1];
			if (L < 0.01f) return;

			float mean = (yb - ya) / L;
			float gA = gradeA ?? mean, gB = gradeB ?? mean;

			for (int i = 0; i < pieces.Count; i++)
			{
				float u = s[i] / L;
				float y = Height(u, ya, yb, gA, gB, L, bump);
				float slope = Slope(u, ya, yb, gA, gB, L, bump);
				var p = pieces[i];
				p.position.y = y;
				p.handle1.y = -slope * Flat(p.handle1).magnitude;
				p.handle2.y = slope * Flat(p.handle2).magnitude;
				pieces[i] = p;
			}
			// Endpunkte exakt halten
			var first = pieces[0]; first.position.y = ya; pieces[0] = first;
			var last = pieces[pieces.Count - 1]; last.position.y = yb; pieces[pieces.Count - 1] = last;

			an.Clear();
			an.AddRange(pieces);
		}

		/// <summary>Steigungen an den Enden (dy/ds in Fahrtrichtung A→B) eines Profils – für die Anzeige.</summary>
		public static void EndGrades(ArcResult arc, out float gA, out float gB)
		{
			var an = arc.anchors;
			gA = gB = 0f;
			if (an.Count < 2) return;
			var h2 = an[0].handle2; float l2 = Flat(h2).magnitude;
			var h1 = an[an.Count - 1].handle1; float l1 = Flat(h1).magnitude;
			gA = l2 > 1e-4f ? h2.y / l2 : 0f;
			gB = l1 > 1e-4f ? -h1.y / l1 : 0f;
		}

		/// <summary>Höhe an der Stelle u (0 = A, 1 = B).</summary>
		public static float Height(float u, float ya, float yb, float gA, float gB, float L, float bump)
		{
			float u2 = u * u, u3 = u2 * u;
			float h00 = 2f * u3 - 3f * u2 + 1f;
			float h10 = u3 - 2f * u2 + u;
			float h01 = -2f * u3 + 3f * u2;
			float h11 = u3 - u2;
			float w = 1f - u;
			return h00 * ya + h10 * L * gA + h01 * yb + h11 * L * gB + bump * 16f * u2 * w * w;
		}

		/// <summary>dy/ds an der Stelle u.</summary>
		public static float Slope(float u, float ya, float yb, float gA, float gB, float L, float bump)
		{
			float u2 = u * u;
			float d00 = 6f * u2 - 6f * u;
			float d10 = 3f * u2 - 4f * u + 1f;
			float d01 = -6f * u2 + 6f * u;
			float d11 = 3f * u2 - 2f * u;
			// d/du [16 u² (1−u)²] = 32 u (1−u)(1−2u)
			float db = 32f * u * (1f - u) * (1f - 2f * u);
			float dydu = d00 * ya + d10 * L * gA + d01 * yb + d11 * L * gB + bump * db;
			return dydu / L;
		}

		private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

		private static float HorizontalLength(Anchor a, Anchor b)
		{
			Vector3 p0 = Flat(a.position), p1 = p0 + Flat(a.handle2), p3 = Flat(b.position), p2 = p3 + Flat(b.handle1);
			float len = 0f;
			Vector3 prev = p0;
			const int n = 16;
			for (int i = 1; i <= n; i++)
			{
				Vector3 q = Cubic(p0, p1, p2, p3, (float)i / n);
				len += (q - prev).magnitude;
				prev = q;
			}
			return len;
		}

		/// <summary>Jedes Segment in gleich viele Stücke teilen (exakt: Teilkurve über Ableitungen).</summary>
		private static List<Anchor> Subdivide(List<Anchor> an)
		{
			float maxSeg = 0f;
			for (int i = 0; i + 1 < an.Count; i++) maxSeg = Mathf.Max(maxSeg, HorizontalLength(an[i], an[i + 1]));
			int n = Mathf.Clamp(Mathf.CeilToInt(maxSeg / MaxPiece), 1, 64);

			var result = new List<Anchor>();
			for (int sIdx = 0; sIdx + 1 < an.Count; sIdx++)
			{
				Vector3 p0 = an[sIdx].position, p1 = p0 + an[sIdx].handle2, p3 = an[sIdx + 1].position, p2 = p3 + an[sIdx + 1].handle1;
				for (int k = 0; k <= n; k++)
				{
					if (sIdx > 0 && k == 0) continue; // Stoß bereits vom vorigen Segment
					float t = (float)k / n;
					Vector3 pos = Cubic(p0, p1, p2, p3, t);
					Vector3 d = Derivative(p0, p1, p2, p3, t) / (3f * n);
					var a = new Anchor { position = pos, handle1 = -d, handle2 = d };
					// Am Segmentstoß die ursprünglichen Handles des Nachbarsegments übernehmen
					if (k == 0) a.handle1 = an[sIdx].handle1 / n;
					if (k == n && sIdx + 1 < an.Count - 1)
					{
						Vector3 q0 = an[sIdx + 1].position, q1 = q0 + an[sIdx + 1].handle2;
						a.handle2 = (q1 - q0) / n;
					}
					if (k == n && sIdx + 1 == an.Count - 1) a.handle2 = an[sIdx + 1].handle2 / n;
					result.Add(a);
				}
			}
			var l = result[result.Count - 1]; l.position = an[an.Count - 1].position; result[result.Count - 1] = l;
			return result;
		}

		private static Vector3 Cubic(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
		{
			float u = 1f - t;
			return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
		}

		private static Vector3 Derivative(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
		{
			float u = 1f - t;
			return 3f * u * u * (p1 - p0) + 6f * u * t * (p2 - p1) + 3f * t * t * (p3 - p2);
		}
	}
}
