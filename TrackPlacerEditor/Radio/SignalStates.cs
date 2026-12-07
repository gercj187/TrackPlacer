using System;
using System.Collections.Generic;
using CommsRadioAPI;
using DV;
using TrackPlacer.Data;
using TrackPlacer.World;
using UnityEngine;
using InputAction = CommsRadioAPI.InputAction;

namespace TrackPlacer.Radio
{
	/// <summary>Signal setzen (DV Signals): Laser auf das Gleis (bzw. die Drehscheibe), Mausrad = Option, Klick = ausführen.</summary>
	internal sealed class SignalPlaceState : AStateBehaviour
	{
		private static readonly string[] Options = { "SETZEN", "ART", "RICHTUNG", "SEITE", "BAUART", "VERSATZ", "HÖHE", "ZURÜCK" };
		private readonly int type, sel;
		private readonly bool flip, opposite, old;
		private readonly float offset, height;

		private bool IsTurntable => SignalEditor.Types[type] == "Turntable";

		private static string OptLabel(string o) => o switch
		{
			"SETZEN" => Tr.T("SETZEN", "PLACE"),
			"ART" => Tr.T("ART", "TYPE"),
			"RICHTUNG" => Tr.T("RICHTUNG", "DIRECTION"),
			"SEITE" => Tr.T("SEITE", "SIDE"),
			"BAUART" => Tr.T("BAUART", "STYLE"),
			"VERSATZ" => Tr.T("VERSATZ", "OFFSET"),
			"HÖHE" => Tr.T("HÖHE", "HEIGHT"),
			_ => Tr.T("ZURÜCK", "BACK"),
		};

		public SignalPlaceState(int type = 0, bool flip = false, bool opposite = false, bool old = false, float offset = 0f, float height = 0f, int sel = 0, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Signal setzen", "Place signal"),
			contentText: (message != null ? message + "\n" : "") + Text(type, flip, opposite, old, offset, height),
			actionText: OptLabel(Options[sel]),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.type = type; this.flip = flip; this.opposite = opposite; this.old = old; this.offset = offset; this.height = height; this.sel = sel;
		}

		internal static string Num(float v) => v.ToString("+0.00;-0.00;0.00", System.Globalization.CultureInfo.InvariantCulture) + " m";

		private static string Text(int type, bool flip, bool opposite, bool old, float offset, float height)
		{
			bool tt = SignalEditor.Types[type] == "Turntable";
			string label = SignalEditor.TypeLabel(SignalEditor.Types[type]);
			return tt
				? Tr.T($"{label} · {(old ? "alt" : "neu")}\nSeite {(opposite ? "gegenüber" : "normal")} · Versatz {Num(offset)} · Höhe {Num(height)}\nLaser auf die Drehscheibe (näheres Ende)",
					$"{label} · {(old ? "old" : "new")}\nSide {(opposite ? "opposite" : "normal")} · offset {Num(offset)} · height {Num(height)}\nAim at the turntable (nearer end)")
				: Tr.T($"{label} · {(old ? "alt" : "neu")}\nVorderseite {(flip ? "von dir weg" : "zu dir")} · Seite {(opposite ? "gegenüber" : "normal")}\nVersatz {Num(offset)} · Höhe {Num(height)} · Mausrad = Option",
					$"{label} · {(old ? "old" : "new")}\nFront {(flip ? "away from you" : "towards you")} · side {(opposite ? "opposite" : "normal")}\nOffset {Num(offset)} · height {Num(height)} · wheel = option");
		}

		private SignalPlaceState With(int? type = null, bool? flip = null, bool? opposite = null, bool? old = null, float? offset = null, float? height = null, int? sel = null, string? message = null) =>
			new SignalPlaceState(type ?? this.type, flip ?? this.flip, opposite ?? this.opposite, old ?? this.old, offset ?? this.offset, height ?? this.height, sel ?? this.sel, message);

		public override AStateBehaviour OnUpdate(CommsRadioUtility utility)
		{
			if (Options[sel] != "SETZEN") return this;
			PlacerSession.UpdateHit(utility.SignalOrigin, allowSnap: false);
			Vector3? pos = PlacerSession.GroundHit ?? PlacerSession.Hit;
			if (IsTurntable)
			{
				var end = pos.HasValue ? SignalEditor.TurntableEndNear(pos.Value) : null;
				if (end.HasValue) PlacerSession.ShowCursorAt(end.Value, true); else PlacerSession.HideCursor();
				return this;
			}
			// Jedes Signal rastet auf einer Drehscheiben-Bühne ein (stufenlos, z. B. Rangiersignale) – dreht dann mit
			var ttPoint = pos.HasValue ? SignalEditor.TurntablePointNear(pos.Value) : null;
			if (ttPoint.HasValue) { PlacerSession.ShowCursorAt(ttPoint.Value, true); return this; }
			var rail = pos.HasValue ? RailAt(pos.Value) : null;
			if (rail != null && SignalEditor.ProjectOnTrack(rail, pos!.Value, out Vector3 p, out _, out _, out _) && (new Vector2(p.x - pos.Value.x, p.z - pos.Value.z)).sqrMagnitude < 16f)
				PlacerSession.ShowCursorAt(p, true);
			else PlacerSession.HideCursor();
			return this;
		}

		/// <summary>Drehscheiben-Ende bis 6 m neben dem Laserpunkt (statisch), sonst null.</summary>
		private static Vector3? NearTurntableEnd(Vector3 staticPos)
		{
			var end = SignalEditor.TurntableEndNear(staticPos);
			return end.HasValue && (end.Value - staticPos).sqrMagnitude < 36f ? end : null;
		}

		internal static RailTrack? RailAt(Vector3 staticPos)
		{
			var t = PlacerSession.FindTrackRef(staticPos);
			if (t?.own != null) return TrackBuilder.Built.TryGetValue(t.own.id, out var r) ? r : null;
			return t?.vanilla;
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up) return With(sel: (sel + Options.Length - 1) % Options.Length);
			if (action == InputAction.Down) return With(sel: (sel + 1) % Options.Length);
			switch (Options[sel])
			{
				case "ART": utility.PlaySound(VanillaSoundCommsRadio.Confirm); return With(type: (type + 1) % SignalEditor.Types.Length);
				case "RICHTUNG": utility.PlaySound(VanillaSoundCommsRadio.Confirm); return With(flip: !flip);
				case "SEITE": utility.PlaySound(VanillaSoundCommsRadio.Confirm); return With(opposite: !opposite);
				case "BAUART": utility.PlaySound(VanillaSoundCommsRadio.Confirm); return With(old: !old);
				case "VERSATZ":
					return new SignalValueState(Tr.T("Versatz (+ = weg vom Gleis)", "Offset (+ = away from track)"), offset, -5f, 5f, v => With(offset: v), null);
				case "HÖHE":
					return new SignalValueState(Tr.T("Höhe", "Height"), height, -3f, 5f, v => With(height: v), null);
				case "ZURÜCK": return PlacerMenu.Return();
			}
			Vector3? pos = PlacerSession.GroundHit ?? PlacerSession.Hit;
			bool ok; string err;
			if (IsTurntable)
			{
				if (!pos.HasValue) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return With(message: Tr.T("Keine Drehscheibe unter dem Laser", "No turntable under the laser")); }
				ok = SignalEditor.PlaceTurntable(pos.Value, old, opposite, offset, height, out err);
			}
			else if (pos.HasValue && SignalEditor.TurntablePointNear(pos.Value).HasValue)
				ok = SignalEditor.PlaceOnTurntable(pos.Value, utility.SignalOrigin.forward, SignalEditor.Types[type], old, flip, opposite, offset, height, out err);
			else
			{
				var rail = pos.HasValue ? RailAt(pos.Value) : null;
				if (rail == null) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return With(message: Tr.T("Kein Gleis unter dem Laser", "No track under the laser")); }
				ok = SignalEditor.Place(rail, pos!.Value, utility.SignalOrigin.forward, SignalEditor.Types[type], old, flip, opposite, offset, height, out err);
			}
			utility.PlaySound(ok ? VanillaSoundCommsRadio.Confirm : VanillaSoundCommsRadio.Warning);
			return With(message: ok ? Tr.T("Signal gesetzt", "Signal placed") : ConfirmState.Trim(err));
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not SignalPlaceState) PlacerSession.HideCursor();
		}
	}

	/// <summary>Zahlenwert per Mausrad einstellen (Versatz/Höhe). Klick = übernehmen, sonst zurücksetzen.</summary>
	internal sealed class SignalValueState : AStateBehaviour
	{
		private readonly string label;
		private readonly float value, start, min, max;
		private readonly Func<float, AStateBehaviour> done;
		private readonly Action<float>? preview; // bewegt das Modell um die Änderung (live)
		private bool committed;

		public SignalValueState(string label, float value, float min, float max, Func<float, AStateBehaviour> done, Action<float>? preview, float? start = null) : base(new CommsRadioState(
			titleText: label,
			contentText: Tr.T($"{SignalPlaceState.Num(value)}\nMausrad = ändern (Shift/Strg gröber)\nKlick = übernehmen", $"{SignalPlaceState.Num(value)}\nWheel = change (Shift/Ctrl coarser)\nClick = apply"),
			actionText: Tr.T("ÜBERNEHMEN", "APPLY"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.label = label; this.value = value; this.min = min; this.max = max; this.done = done; this.preview = preview;
			this.start = start ?? value;
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Activate)
			{
				committed = true;
				utility.PlaySound(VanillaSoundCommsRadio.Confirm);
				return done(value);
			}
			float dir = (action == InputAction.Up ? 1f : -1f) * (Main.Settings.invertScroll ? -1f : 1f);
			// Schrittweite wie beim Gleisbau: normal 1 cm, Shift 10 cm, Strg 1 m (Mausrad-Schritte aus den Einstellungen)
			float v = Mathf.Clamp(Mathf.Round((value + dir * PlacerSession.NextStep()) * 100f) / 100f, min, max);
			if (Mathf.Abs(v - value) > 0.0001f) preview?.Invoke(v - value);
			committed = true; // diese Instanz wird ersetzt – Zurücksetzen übernimmt die neue
			return new SignalValueState(label, v, min, max, done, preview, start);
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			// Verlassen ohne Übernehmen (z. B. Funkgerät weggesteckt): Vorschau zurücknehmen
			if (!committed && preview != null && Mathf.Abs(value - start) > 0.0001f) preview(start - value);
		}
	}

	/// <summary>Signal bearbeiten: vorhandenes Signal (automatisch oder eigenes) anzielen, Klick = bearbeiten.</summary>
	internal sealed class SignalEditPickState : AStateBehaviour
	{
		private readonly SignalHandle? target;

		public SignalEditPickState(SignalHandle? target = null, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Signal bearbeiten", "Edit signal"),
			contentText: (message != null ? message + "\n" : "") + (target == null
				? Tr.T("Laser auf ein Signal\nMausrad = Menü", "Aim at a signal\nWheel = menu")
				: Tr.T($"{SignalEditor.TypeLabel(target.type)} ({(target.own != null ? "eigenes" : "automatisch")})\nKlick = bearbeiten", $"{SignalEditor.TypeLabel(target.type)} ({(target.own != null ? "own" : "automatic")})\nClick = edit")),
			actionText: target == null ? Tr.T("ZIELEN", "AIM") : Tr.T("BEARBEITEN", "EDIT"),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.target = target;
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			if (target?.go != null) PlacerSession.HighlightOutline(ObjectDisabler.WireBox(target.go));
			else PlacerSession.ShowHighlight(null);
		}

		public override AStateBehaviour OnUpdate(CommsRadioUtility utility)
		{
			var h = SignalEditor.FindAt(new Ray(utility.SignalOrigin.position, utility.SignalOrigin.forward));
			if (h?.controller == target?.controller) return this;
			return new SignalEditPickState(h);
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action != InputAction.Activate) { PlacerSession.ShowHighlight(null); return PlacerMenu.Return(); }
			if (target == null) { utility.PlaySound(VanillaSoundCommsRadio.Cancel); return new SignalEditPickState(null); } // Klick muss den Zustand wechseln
			utility.PlaySound(VanillaSoundCommsRadio.Confirm);
			return new SignalEditState(target, 0);
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not SignalEditPickState and not SignalEditState) PlacerSession.ShowHighlight(null);
		}
	}

	/// <summary>Ein Signal ändern: entfernen, Art, Seite, Bauart, Versatz, Höhe.</summary>
	internal sealed class SignalEditState : AStateBehaviour
	{
		private static readonly string[] Options = { "ENTFERNEN", "ART", "SEITE", "BAUART", "VERSATZ", "HÖHE", "SOCKEL", "FERTIG" };
		private readonly SignalHandle h;
		private readonly int sel;

		private static string OptLabel(string o) => o switch
		{
			"ENTFERNEN" => Tr.T("ENTFERNEN", "REMOVE"),
			"ART" => Tr.T("ART", "TYPE"),
			"SEITE" => Tr.T("SEITE", "SIDE"),
			"BAUART" => Tr.T("BAUART", "STYLE"),
			"VERSATZ" => Tr.T("VERSATZ", "OFFSET"),
			"HÖHE" => Tr.T("HÖHE", "HEIGHT"),
			"SOCKEL" => Tr.T("SOCKEL", "BASE"),
			_ => Tr.T("FERTIG", "DONE"),
		};

		public SignalEditState(SignalHandle h, int sel, string? message = null) : base(new CommsRadioState(
			titleText: Tr.T("Signal bearbeiten", "Edit signal"),
			contentText: (message != null ? message + "\n" : "") +
				Tr.T($"{SignalEditor.TypeLabel(h.type)} · {(h.old ? "alt" : "neu")} · Seite {(h.opposite ? "gegenüber" : "normal")}\nVersatz {SignalPlaceState.Num(h.offset)} · Höhe {SignalPlaceState.Num(h.height)}{(h.hideBase ? " · ohne Sockel" : "")}\n{(h.own != null ? "Eigenes Signal" : "Automatisches Signal")}{(h.canRebuild ? "" : " (nur entfernen)")}",
					$"{SignalEditor.TypeLabel(h.type)} · {(h.old ? "old" : "new")} · side {(h.opposite ? "opposite" : "normal")}\nOffset {SignalPlaceState.Num(h.offset)} · height {SignalPlaceState.Num(h.height)}{(h.hideBase ? " · no base" : "")}\n{(h.own != null ? "Own signal" : "Automatic signal")}{(h.canRebuild ? "" : " (remove only)")}"),
			actionText: OptLabel(Options[sel]),
			buttonBehaviour: ButtonBehaviourType.Override))
		{
			this.h = h; this.sel = sel;
		}

		public override void OnEnter(CommsRadioUtility utility, AStateBehaviour? previous)
		{
			if (h.go != null) PlacerSession.HighlightOutline(ObjectDisabler.WireBox(h.go));
		}

		private bool lastOk;
		// Zuletzt versuchte, aber nicht baubare Art (z. B. Vorsignal ohne Hauptsignal voraus) – Durchschalten macht dahinter weiter
		private static string? s_failedType;
		private static Vector3 s_failedPos;

		private AStateBehaviour Apply(string type, bool old, bool opposite, float offset, float height, bool? hideBase = null)
		{
			var nh = SignalEditor.Rebuild(h, type, old, opposite, offset, height, out string err, hideBase);
			lastOk = nh != null && string.IsNullOrEmpty(err);
			if (nh == null)
			{
				PlacerSession.ShowHighlight(null);
				return new SignalEditPickState(null, ConfirmState.Trim(err));
			}
			// Fehler, aber altes Signal wiederhergestellt: Grund anzeigen, Auswahl bleibt (z. B. beim Durchschalten der Art)
			return new SignalEditState(nh, sel, string.IsNullOrEmpty(err) ? null : SignalEditor.TypeLabel(type) + ": " + ConfirmState.Trim(err));
		}

		public override AStateBehaviour OnAction(CommsRadioUtility utility, InputAction action)
		{
			if (action == InputAction.Up) return new SignalEditState(h, (sel + Options.Length - 1) % Options.Length);
			if (action == InputAction.Down) return new SignalEditState(h, (sel + 1) % Options.Length);
			string err;
			switch (Options[sel])
			{
				case "ENTFERNEN":
				{
					bool ok = SignalEditor.Remove(h, out err);
					utility.PlaySound(ok ? VanillaSoundCommsRadio.Confirm : VanillaSoundCommsRadio.Warning);
					PlacerSession.ShowHighlight(null);
					return new SignalEditPickState(null, ok ? Tr.T("Signal entfernt", "Signal removed") : ConfirmState.Trim(err));
				}
				case "FERTIG":
					PlacerSession.ShowHighlight(null);
					return new SignalEditPickState(null);
				case "SOCKEL":
				{
					if (!h.canRebuild) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return new SignalEditState(h, sel); }
					var ns = Apply(h.type, h.old, h.opposite, h.offset, h.height, !h.hideBase);
					utility.PlaySound(lastOk ? VanillaSoundCommsRadio.Confirm : VanillaSoundCommsRadio.Warning);
					return ns;
				}
				case "VERSATZ":
					if (!h.canRebuild) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return new SignalEditState(h, sel); }
					return new SignalValueState(Tr.T("Versatz (+ = weg vom Gleis)", "Offset (+ = away from track)"), h.offset, -5f, 5f,
						v => Apply(h.type, h.old, h.opposite, v, h.height), d => SignalEditor.PreviewMove(h, d, 0f));
				case "HÖHE":
					if (!h.canRebuild) { utility.PlaySound(VanillaSoundCommsRadio.Warning); return new SignalEditState(h, sel); }
					return new SignalValueState(Tr.T("Höhe", "Height"), h.height, -3f, 5f,
						v => Apply(h.type, h.old, h.opposite, h.offset, v), d => SignalEditor.PreviewMove(h, 0f, d));
			}
			string type = h.type; bool old = h.old, opposite = h.opposite;
			if (Options[sel] == "ART")
			{
				// Auf der Drehscheibe: alle Arten außer Vorsignal/Wiederholer (inkl. zurück zum Drehscheibensignal);
				// auf normalen Gleisen: alle außer Drehscheibensignal
				bool onTurntable = type == "Turntable" || h.own?.turntable == true;
				string from = s_failedType != null && (s_failedPos - h.position).sqrMagnitude < 1f ? s_failedType : type;
				int i = Array.IndexOf(SignalEditor.Types, from);
				// Arten, die hier nicht baubar sind (z. B. Vorsignal ohne Hauptsignal voraus), gleich überspringen
				for (int n = 0; n < SignalEditor.Types.Length; n++)
				{
					i = (i + 1) % SignalEditor.Types.Length;
					string t = SignalEditor.Types[i];
					if (onTurntable ? (t == "Distant" || t == "Repeater") : t == "Turntable") continue;
					if (t != h.type && !SignalEditor.CanBuild(h, t)) continue;
					break;
				}
				type = SignalEditor.Types[i];
			}
			else if (Options[sel] == "SEITE") opposite = !opposite;
			else if (Options[sel] == "BAUART") old = !old;
			var next = Apply(type, old, opposite, h.offset, h.height);
			utility.PlaySound(lastOk ? VanillaSoundCommsRadio.Confirm : VanillaSoundCommsRadio.Warning);
			// Art nicht baubar: beim nächsten Klick auf ART mit der übernächsten Art weitermachen
			if (Options[sel] == "ART")
			{
				s_failedType = !lastOk && next is SignalEditState ? type : null;
				s_failedPos = h.position;
			}
			return next;
		}

		public override void OnLeave(CommsRadioUtility utility, AStateBehaviour? next)
		{
			if (next is not SignalEditState and not SignalEditPickState and not SignalValueState) PlacerSession.ShowHighlight(null);
		}
	}
}
