using System;
using CommsRadioAPI;
using DV;
using TrackPlacer.Data;
using TrackPlacer.World;
using UnityEngine;
using InputAction = CommsRadioAPI.InputAction;

namespace TrackPlacer.Radio
{
	// ======================================================================
	// Gleisobjekte → Streckenschilder: Geschwindigkeit, Ankündigung, Steigung (Schilder des Spiels)
	// Laser auf den Boden = Vorschau · Mausrad = Option · Klick = ausführen · eigenes Schild anzielen = bearbeiten
	// ======================================================================

	internal static class SpeedSignText
	{
		public static string Opt(string o) => o switch
		{
			"SETZEN" => Tr.T("SETZEN", "PLACE"),
			"ART" => Tr.T("ART", "TYPE"),
			"WERT" => Tr.T("WERT", "VALUE"),
			"DREHEN" => Tr.T("DREHEN", "ROTATE"),
			"ENTFERNEN" => Tr.T("ENTFERNEN", "REMOVE"),
			"FERTIG" => Tr.T("FERTIG", "DONE"),
			_ => Tr.T("ZURÜCK", "BACK"),
		};

		public static float DefaultValue(string kind) => SpeedSignBuilder.IsGrade(kind) ? 1.0f : 60f;

		/// <summary>Mausrad-Schritt: Geschwindigkeit 10 km/h (Shift/Strg 50), Steigung 0,1 % (Shift/Strg 1 %).</summary>
		public static float Step(string kind)
		{
			bool big = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
			return SpeedSignBuilder.IsGrade(kind) ? (big ? 1f : 0.1f) : (big ? 50f : 10f);
		}
	}

	/// <summary>Zahl per Mausrad einstellen (Wert oder Drehung). Klick = übernehmen.</summary>
	internal sealed class SpeedNumberState : AStateBehaviour
	{
		private readonly string title;
		private readonly float value, min, max;
		private readonly Func<float, string> format;
		private readonly Func<float> step;
		private readonly Func<float, AStateBehaviour> done;
		private readonly Action<float>? preview;
		private readonly bool wrap;

		public SpeedNumberState(string title, float value, float min, float max, Func<float, string> format, Func<float> step,
			Func<float, AStateBehaviour> done, Action<float>? preview = null, bool wrap = false) : base(new CommsRadioState(
			titleText: title,
			contentText: Tr.T($"{format(value)}\nMausrad = ändern (Shift/Strg gröber)\nKlick = übernehmen", $"{format(value)}\nWheel = change (Shift/Ctrl coarser)\nClick = apply"),
			actionText: Tr.T("ÜBERNEHMEN", "APPLY"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.title = title; this.value = value; this.min = min; this.max = max; this.format = format; this.step = step;
			this.done = done; this.preview = preview; this.wrap = wrap;
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Activate) { utility.PlaySound(VanillaSoundCommsRadio.Confirm); return done(value); }
			float dir = (action == InputAction.Up ? 1f : -1f) * (Main.Settings.invertScroll ? -1f : 1f);
			float v = value + dir * step();
			v = wrap ? Mathf.Repeat(v, max) : Mathf.Clamp(v, min, max);
			v = Mathf.Round(v * 100f) / 100f;
			preview?.Invoke(v);
			return new SpeedNumberState(title, v, min, max, format, step, done, preview, wrap);
		}
	}

	internal sealed class SpeedSignPlaceState : AStateBehaviour
	{
		private static readonly string[] Options = { "SETZEN", "ART", "WERT", "DREHEN", "ZURÜCK" };
		private readonly int kind, sel;
		private readonly float value, turn;
		private readonly PlacedSpeedSign? existing;

		private string Kind => SpeedSignBuilder.Kinds[kind];

		public SpeedSignPlaceState(int kind = 0, float value = 60f, float turn = 0f, int sel = 0, PlacedSpeedSign? existing = null, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Streckenschild", "Track-side sign"),
			contentText: (message != null ? message + "\n" : "") + (existing != null
				? Tr.T($"{SpeedSignBuilder.KindLabel(existing.kind)} {SpeedSignBuilder.ValueLabel(existing.kind, existing.value)}\nKlick = bearbeiten", $"{SpeedSignBuilder.KindLabel(existing.kind)} {SpeedSignBuilder.ValueLabel(existing.kind, existing.value)}\nClick = edit")
				: Tr.T($"{SpeedSignBuilder.KindLabel(SpeedSignBuilder.Kinds[kind])} · {SpeedSignBuilder.ValueLabel(SpeedSignBuilder.Kinds[kind], value)}\nGedreht {turn:0}° · Laser auf den Boden\nMausrad = Option",
					$"{SpeedSignBuilder.KindLabel(SpeedSignBuilder.Kinds[kind])} · {SpeedSignBuilder.ValueLabel(SpeedSignBuilder.Kinds[kind], value)}\nTurned {turn:0}° · aim at the ground\nWheel = option")),
			actionText: existing != null && sel == 0 ? Tr.T("BEARBEITEN", "EDIT") : SpeedSignText.Opt(Options[sel]),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.kind = kind; this.value = value; this.turn = turn; this.sel = sel; this.existing = existing;
		}

		private SpeedSignPlaceState With(int? kind = null, float? value = null, float? turn = null, int? sel = null, PlacedSpeedSign? existing = null, string? message = null) =>
			new SpeedSignPlaceState(kind ?? this.kind, value ?? this.value, turn ?? this.turn, sel ?? this.sel, existing, message);

		private float Yaw(CommsRadioUtility u) => Mathf.Repeat(u.SignalOrigin.eulerAngles.y + 180f + turn, 360f);

		public override AStateBehaviour OnUpdate(CommsRadioUtility utility)
		{
			if (Options[sel] != "SETZEN") { SpeedSignBuilder.HidePreview(); return this; }
			var ex = SpeedSignBuilder.SignAt(RadioRay.HitTransform(utility.SignalOrigin, out _));
			if (ex != null)
			{
				SpeedSignBuilder.HidePreview();
				if (ex == existing) return this;
				if (SpeedSignBuilder.Built.TryGetValue(ex.id, out var go) && go != null) PlacerSession.HighlightOutline(ObjectDisabler.WireBox(go));
				return With(existing: ex);
			}
			if (existing != null) { PlacerSession.ShowHighlight(null); return With(); }
			PlacerSession.UpdateHit(utility.SignalOrigin, allowSnap: false);
			if (PlacerSession.GroundHit.HasValue) SpeedSignBuilder.ShowPreview(Kind, PlacerSession.GroundHit.Value, Yaw(utility));
			else SpeedSignBuilder.HidePreview();
			return this;
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up) return With(sel: (sel + Options.Length - 1) % Options.Length);
			if (action == InputAction.Down) return With(sel: (sel + 1) % Options.Length);
			switch (Options[sel])
			{
				case "ART":
				{
					int k = (kind + 1) % SpeedSignBuilder.Kinds.Length;
					string nk = SpeedSignBuilder.Kinds[k];
					// Einheit wechselt (km/h ↔ %): passenden Startwert nehmen
					float v = SpeedSignBuilder.IsGrade(nk) == SpeedSignBuilder.IsGrade(Kind) ? value : SpeedSignText.DefaultValue(nk);
					utility.PlaySound(VanillaSoundCommsRadio.Confirm);
					return With(kind: k, value: v);
				}
				case "WERT":
					if (!SpeedSignBuilder.HasValue(Kind)) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return With(message: Tr.T("Diese Art hat keinen Wert", "This type has no value")); }
					return new SpeedNumberState(SpeedSignBuilder.KindLabel(Kind), value,
						SpeedSignBuilder.IsGrade(Kind) ? 0.1f : 10f, SpeedSignBuilder.IsGrade(Kind) ? 9.9f : 200f,
						v => SpeedSignBuilder.ValueLabel(Kind, v), () => SpeedSignText.Step(Kind), v => With(value: v));
				case "DREHEN":
					return new SpeedNumberState(Tr.T("Drehen", "Rotate"), turn, 0f, 360f, v => $"{v:0}°", PlacerSession.NextAngleStep, v => With(turn: v), null, wrap: true);
				case "ZURÜCK":
					SpeedSignBuilder.HidePreview();
					PlacerSession.ShowHighlight(null);
					return PlacerMenu.Return();
			}
			// SETZEN
			if (existing != null) { utility.PlaySound(VanillaSoundCommsRadio.Confirm); return new SpeedSignEditState(existing, 0); }
			if (!PlacerSession.GroundHit.HasValue) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return With(message: Tr.T("Kein Boden unter dem Laser", "No ground under the laser")); }
			var s = new PlacedSpeedSign
			{
				position = PlacedTrack.FromVec(PlacerSession.GroundHit.Value),
				yaw = Yaw(utility),
				kind = Kind,
				value = value,
			};
			if (!SpeedSignBuilder.Build(s, out string err)) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return With(message: ConfirmState.Trim(err)); }
			LayoutStore.Layout.speedSigns.Add(s);
			LayoutStore.SaveQuiet();
			Main.Log($"Streckenschild gesetzt: {s.kind} {SpeedSignBuilder.ValueLabel(s.kind, s.value)} bei {s.Position}");
			utility.PlaySound(VanillaSoundCommsRadio.Confirm);
			return With(message: Tr.T("Schild gesetzt", "Sign placed"));
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not SpeedSignPlaceState and not SpeedNumberState) { SpeedSignBuilder.HidePreview(); PlacerSession.ShowHighlight(null); }
		}
	}

	internal sealed class SpeedSignEditState : AStateBehaviour
	{
		private static readonly string[] Options = { "ART", "WERT", "DREHEN", "ENTFERNEN", "FERTIG" };
		private readonly PlacedSpeedSign s;
		private readonly int sel;

		public SpeedSignEditState(PlacedSpeedSign s, int sel, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Streckenschild bearbeiten", "Edit track-side sign"),
			contentText: (message != null ? message + "\n" : "") + $"{SpeedSignBuilder.KindLabel(s.kind)}\n{SpeedSignBuilder.ValueLabel(s.kind, s.value)} · {s.yaw:0}°",
			actionText: SpeedSignText.Opt(Options[sel]),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.s = s; this.sel = sel;
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			if (SpeedSignBuilder.Built.TryGetValue(s.id, out var go) && go != null) PlacerSession.HighlightOutline(ObjectDisabler.WireBox(go));
		}

		private AStateBehaviour Commit(string? message = null)
		{
			LayoutStore.SaveQuiet();
			bool ok = SpeedSignBuilder.Rebuild(s, out string err);
			if (SpeedSignBuilder.Built.TryGetValue(s.id, out var go) && go != null) PlacerSession.HighlightOutline(ObjectDisabler.WireBox(go));
			return new SpeedSignEditState(s, sel, ok ? message : ConfirmState.Trim(err));
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up) return new SpeedSignEditState(s, (sel + Options.Length - 1) % Options.Length);
			if (action == InputAction.Down) return new SpeedSignEditState(s, (sel + 1) % Options.Length);
			switch (Options[sel])
			{
				case "ART":
				{
					int k = (Array.IndexOf(SpeedSignBuilder.Kinds, s.kind) + 1) % SpeedSignBuilder.Kinds.Length;
					string nk = SpeedSignBuilder.Kinds[k];
					if (SpeedSignBuilder.IsGrade(nk) != SpeedSignBuilder.IsGrade(s.kind)) s.value = SpeedSignText.DefaultValue(nk);
					s.kind = nk;
					utility.PlaySound(VanillaSoundCommsRadio.Confirm);
					return Commit();
				}
				case "WERT":
					if (!SpeedSignBuilder.HasValue(s.kind)) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return new SpeedSignEditState(s, sel, Tr.T("Diese Art hat keinen Wert", "This type has no value")); }
					return new SpeedNumberState(SpeedSignBuilder.KindLabel(s.kind), s.value,
						SpeedSignBuilder.IsGrade(s.kind) ? 0.1f : 10f, SpeedSignBuilder.IsGrade(s.kind) ? 9.9f : 200f,
						v => SpeedSignBuilder.ValueLabel(s.kind, v), () => SpeedSignText.Step(s.kind), v => { s.value = v; return Commit(); });
				case "DREHEN":
					return new SpeedNumberState(Tr.T("Drehen", "Rotate"), s.yaw, 0f, 360f, v => $"{v:0}°", PlacerSession.NextAngleStep,
						v => { s.yaw = v; return Commit(); },
						v => { if (SpeedSignBuilder.Built.TryGetValue(s.id, out var go) && go != null) go.transform.rotation = Quaternion.Euler(0f, v, 0f); },
						wrap: true);
				case "ENTFERNEN":
					LayoutStore.Layout.speedSigns.Remove(s);
					LayoutStore.SaveQuiet();
					SpeedSignBuilder.Remove(s.id);
					PlacerSession.ShowHighlight(null);
					utility.PlaySound(VanillaSoundCommsRadio.Confirm);
					return new SpeedSignPlaceState(message: Tr.T("Schild entfernt", "Sign removed"));
			}
			PlacerSession.ShowHighlight(null);
			return new SpeedSignPlaceState(Math.Max(0, Array.IndexOf(SpeedSignBuilder.Kinds, s.kind)), s.value);
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not SpeedSignEditState and not SpeedNumberState) PlacerSession.ShowHighlight(null);
		}
	}
}
