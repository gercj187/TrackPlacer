using UnityEngine;

namespace TrackPlacer.World
{
	/// <summary>
	/// Kamera-Neigung in Gleisüberhöhungen (optional). Das Spiel lässt die Spielerkamera erst ab einem bestimmten
	/// Kippwinkel der Lok mitkippen und richtet sie danach nicht immer wieder auf (beim Aussteigen bleibt das Bild schräg).
	/// Mit diesem Ausgleich, kurz vor jedem Rendern der Hauptkamera:
	///  • im Fahrzeug: die seitliche Neigung der Kamera folgt exakt dem Fahrzeug – jedes Grad Überhöhung kommt sofort an
	///  • außerhalb: Kamera wieder gerade (seitliche Neigung bis MaxRoll Grad wird herausgenommen)
	/// Blickrichtung und Neigung nach oben/unten bleiben unverändert. Größere Winkel (Umkippen/Entgleisen) bleiben dem
	/// Spiel überlassen. In VR wird nichts verändert.
	/// </summary>
	internal sealed class CameraLevelFix : MonoBehaviour
	{
		public static bool Enabled = false;
		public static float MaxRoll = 15f;

		private static CameraLevelFix? s_instance;

		public static void Ensure()
		{
			if (s_instance != null) return;
			var go = new GameObject("[TrackPlacer] CameraLevelFix");
			DontDestroyOnLoad(go);
			s_instance = go.AddComponent<CameraLevelFix>();
		}

		private void OnEnable() => Camera.onPreCull += OnPreCullAny;
		private void OnDisable() => Camera.onPreCull -= OnPreCullAny;

		private static void OnPreCullAny(Camera cam)
		{
			if (!Enabled || MaxRoll <= 0f || cam == null || cam != Camera.main) return;
			if (cam.stereoEnabled) return; // VR: Kopfbewegung gehört dem Headset
			Transform t = cam.transform;
			Vector3 f = t.forward;
			if (Mathf.Abs(f.y) > 0.98f) return; // senkrecht nach oben/unten: Roll nicht definiert

			TrainCar? car = null;
			try { car = PlayerManager.Car; } catch { }
			Vector3 up = Vector3.up;
			if (car != null)
			{
				// Neigung des Fahrzeugs (gegen die Senkrechte); beim Umkippen/Entgleisen nicht eingreifen
				Vector3 carUp = car.transform.up;
				if (Vector3.Angle(carUp, Vector3.up) > MaxRoll) return;
				up = carUp;
			}
			Quaternion target = Quaternion.LookRotation(f, up);
			float roll = Vector3.Angle(t.up, target * Vector3.up);
			if (roll < 0.01f) return;
			if (car == null && roll > MaxRoll) return; // außerhalb: nur gerade richten, keine großen Winkel
			t.rotation = target;
		}
	}
}
