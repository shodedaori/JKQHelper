using Nexile.GlueSolvent;
using Nexile.GlueSolvent.Brain.Neuron.Definition;
using Nexile.GlueSolvent.Utility;
using Nexile.JKQuest;
using Nexile.JKQuest.Physics.Platforms;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace JKQHelper;

// Attached to JKQManager's own gameObject via Harmony Awake postfix.
// JKQManager is in the normal Unity update loop, so this component will
// receive Update() and OnGUI() callbacks reliably.
public sealed class OverlayBehaviour : MonoBehaviour
{
	private const float FrameRateFixCounteract = 0.9884679f;
	private const float UiScale = 2f;
	private const float TextUiScale = UiScale * 0.5f;
	private const float PanelWidth = 300f * TextUiScale;
	private const float PanelHeight = 150f * TextUiScale;
	private const float PanelAnchorX = 0.5f;
	private const float PanelAnchorY = 0f;
	private const float ChargeBarAnchorY = 0.85f;
	private const float ContentPadding = 8f * TextUiScale;
	private const float BarWidth = 284f * UiScale;
	private const float BarHeight = 14f * UiScale;
	private const float ChargeFramePadding = 4f * UiScale;
	private const float ChargeFrameWidth = BarWidth + ChargeFramePadding * 2f;
	private const float ChargeFrameHeight = BarHeight + ChargeFramePadding * 2f;
	private const float TickWidth = 2f * UiScale;
	private const float FlySpeed = 12f;
	private const float FlyFastMultiplier = 2.5f;
	private static readonly PropertyInfo TimeMultiplierProperty =
		typeof(SolventState).GetProperty("TimeMultiplier", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
	private static readonly float[] ChargeTickFrames = { 3f, 6f, 9f, 12f, 15f, 18f };
	private static readonly Color[] ChargeTickColors =
	{
		Color.red,
		Color.yellow,
		Color.green,
		Color.blue,
		new Color(0.65f, 0.25f, 1f, 1f),
		Color.black
	};

	// UGUI overlay
	private Canvas _canvas;
	private Image _fillBar;
	private RectTransform[] _chargeTicks;
	private TextMeshProUGUI _angleText;
	private TextMeshProUGUI _infoText;
	private bool _uiBuilt;

	// Cached game state
	private bool _playerReady;
	private string _diagText = "initializing";
	private bool _isCharging;
	private int _stateTag;
	private float _chargePercent;
	private float _chargeFrames;
	private float _maxCharge;
	private float _launchAngleDegrees;
	private float _vx, _vy, _ax, _ay;
	private int _facing;
	private bool _grounded;
	private bool _flyEnabled;

	private float _nextDiagLog;

	private void Start()
	{
		Plugin.Log?.LogInfo($"OverlayBehaviour.Start on '{gameObject.name}'. Building UGUI overlay.");
		BuildUGUI();
	}

	private void Update()
	{
		UpdateGameState();
		UpdateFlyCommand();
		if (_uiBuilt) UpdateUGUI();
	}

	private void OnGUI()
	{
		// The Canvas path is stable now. Keeping the IMGUI fallback enabled draws
		// the same stats twice, which makes the overlay look stacked/blurred.
	}

	// ── Game state ────────────────────────────────────────────────────

	private void UpdateGameState()
	{
		if (!TryGetPlayerState(out SolventState state, out string diag))
		{
			if (Time.unscaledTime >= _nextDiagLog)
			{
				_nextDiagLog = Time.unscaledTime + 5f;
				Plugin.Log?.LogInfo($"[TrajectoryUI] {diag}");
			}
			_playerReady = false;
			_diagText = diag;
			return;
		}

		_playerReady = true;
		_isCharging  = JumpNeuronHelper.IsChargingJump(state);
		_stateTag    = state.Storage.StateTag;
		bool shield  = _stateTag == 84;
		JumpNeuronHelper.IJumpConfig cfg = shield
			? ResolveShieldJumpConfig(state)
			: PlatformMaterialConfig.Get(state).JumpConfig;
		float limit = state.IsCursed(CurseEffect.IncreasedMaxJumpCharge) ? 1.1f : 1f;
		float raw = _isCharging
			? Mathf.Clamp(ComputeChargeRatio(state, cfg.MaxCharge, GetMaxPrecharge(_stateTag, state)), 0f, limit)
			: 0f;
		_chargePercent = limit <= 0f ? 0f : Mathf.Clamp01(raw / limit);
		_chargeFrames  = raw * cfg.MaxCharge;
		_maxCharge     = cfg.MaxCharge;
		Vector2 v = _isCharging ? ComputePreviewVelocity(state, cfg, raw) : Vector2.zero;
		_vx = v.x; _vy = v.y;
		_facing  = state.Storage.ScaleX;
		_launchAngleDegrees = ComputeLaunchAngleDegrees(v, _facing);
		_grounded = state.Storage.IsOnGround;
		Vector2 a = _isCharging ? ComputeRightFacing(state, cfg, raw) : Vector2.zero;
		_ax = a.x; _ay = a.y;
	}

	// ── UGUI ─────────────────────────────────────────────────────────

	private void BuildUGUI()
	{
		var canvasGo = new GameObject("JKQHelper_Canvas");
		canvasGo.transform.SetParent(transform, false);
		_canvas = canvasGo.AddComponent<Canvas>();
		_canvas.renderMode = RenderMode.ScreenSpaceOverlay;
		_canvas.sortingOrder = 32767;
		canvasGo.AddComponent<CanvasScaler>();
		canvasGo.AddComponent<GraphicRaycaster>();

		var panel = new GameObject("Panel");
		panel.transform.SetParent(canvasGo.transform, false);
		RectTransform pr = panel.AddComponent<RectTransform>();
		pr.anchorMin = pr.anchorMax = new Vector2(PanelAnchorX, PanelAnchorY);
		pr.pivot = new Vector2(0.5f, 0f);
		pr.anchoredPosition = Vector2.zero;
		pr.sizeDelta = new Vector2(PanelWidth, PanelHeight);
		panel.AddComponent<Image>().color = new Color(0.10f, 0.10f, 0.13f, 0.85f);

		var chargeBar = new GameObject("ChargeBar");
		chargeBar.transform.SetParent(canvasGo.transform, false);
		RectTransform chargeRect = chargeBar.AddComponent<RectTransform>();
		chargeRect.anchorMin = chargeRect.anchorMax = new Vector2(0.5f, ChargeBarAnchorY);
		chargeRect.pivot = new Vector2(0.5f, 0.5f);
		chargeRect.anchoredPosition = Vector2.zero;
		chargeRect.sizeDelta = new Vector2(ChargeFrameWidth, ChargeFrameHeight);

		var shadow = MakeRect("Shadow", chargeRect, new Vector2(3f * UiScale, -3f * UiScale), new Vector2(ChargeFrameWidth, ChargeFrameHeight));
		shadow.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.45f);

		var frame = MakeRect("Frame", chargeRect, Vector2.zero, new Vector2(ChargeFrameWidth, ChargeFrameHeight));
		frame.AddComponent<Image>().color = new Color(0.82f, 0.82f, 0.76f, 0.95f);

		// Charge bar bg
		var barBg = MakeRect("BarBg", chargeRect, new Vector2(ChargeFramePadding, -ChargeFramePadding), new Vector2(BarWidth, BarHeight));
		barBg.AddComponent<Image>().color = new Color(0.02f, 0.025f, 0.03f, 1f);

		// Charge bar fill
		var barFill = MakeRect("BarFill", chargeRect, new Vector2(ChargeFramePadding, -ChargeFramePadding), new Vector2(0f, BarHeight));
		_fillBar = barFill.AddComponent<Image>();
		_fillBar.color = Color.white;

		var shine = MakeRect("TopShine", chargeRect, new Vector2(ChargeFramePadding, -ChargeFramePadding), new Vector2(BarWidth, Mathf.Max(2f, BarHeight * 0.22f)));
		shine.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.24f);

		_chargeTicks = new RectTransform[ChargeTickFrames.Length];
		for (int i = 0; i < ChargeTickFrames.Length; i++)
		{
			var tick = MakeRect($"Tick_{ChargeTickFrames[i]:0}", chargeRect, new Vector2(ChargeFramePadding, -ChargeFramePadding), new Vector2(TickWidth * 2.25f, BarHeight + ChargeFramePadding));
			RectTransform tickRect = tick.GetComponent<RectTransform>();
			tick.AddComponent<Image>().color = new Color(0.82f, 0.82f, 0.76f, 0.95f);

			var tickFill = MakeRect("Fill", tickRect, new Vector2(TickWidth * 0.6f, -ChargeFramePadding * 0.5f), new Vector2(TickWidth, BarHeight));
			tickFill.AddComponent<Image>().color = ChargeTickColors[i];

			var tickShine = MakeRect("Shine", tickRect, new Vector2(TickWidth * 0.6f, -ChargeFramePadding * 0.5f), new Vector2(TickWidth, Mathf.Max(2f, BarHeight * 0.22f)));
			tickShine.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.24f);

			_chargeTicks[i] = tickRect;
		}

		var angleTextGo = MakeRect("AngleText", chargeRect, new Vector2(ChargeFrameWidth + 10f * UiScale, 0f), new Vector2(72f * UiScale, ChargeFrameHeight));
		_angleText = angleTextGo.AddComponent<TextMeshProUGUI>();
		_angleText.text = "--";
		_angleText.fontSize = 20f * UiScale;
		_angleText.alignment = TextAlignmentOptions.Center;
		_angleText.color = Color.white;
		_angleText.enableWordWrapping = false;

		// Text
		var textGo = MakeRect("Text", pr, new Vector2(ContentPadding, -26f * TextUiScale), new Vector2(284f * TextUiScale, 116f * TextUiScale));
		_infoText = textGo.AddComponent<TextMeshProUGUI>();
		_infoText.text = "JKQ Helper ready";
		_infoText.fontSize = 13f * TextUiScale;
		_infoText.color = Color.white;
		_infoText.enableWordWrapping = false;
		_infoText.overflowMode = TextOverflowModes.Overflow;

		_uiBuilt = true;
		Plugin.Log?.LogInfo("UGUI overlay built successfully.");
	}

	private void UpdateUGUI()
	{
		if (_fillBar != null)
			_fillBar.rectTransform.sizeDelta = new Vector2(BarWidth * _chargePercent, BarHeight);

		UpdateChargeTicks();
		UpdateAngleText();

		if (_infoText == null) return;
		if (!_playerReady)
		{
			_infoText.text = "Waiting: " + _diagText;
			return;
		}
		string status = _isCharging ? "Charging" : "Idle";
		_infoText.text =
			$"{status}  Tag:{_stateTag}  Charge:{_chargeFrames:F1}/{_maxCharge}\n" +
			$"Vx:{_vx:F2}  Vy:{_vy:F2}\n" +
			$"Facing:{_facing:+#;-#;0}  Grounded:{_grounded}\n" +
			$"Arrow: {_ax:F2}, {_ay:F2}  Fly:{(_flyEnabled ? "ON" : "OFF")}";
	}

	private void UpdateFlyCommand()
	{
		if (Input.GetKeyDown(KeyCode.F1))
		{
			_flyEnabled = !_flyEnabled;
			Plugin.Log?.LogInfo($"Fly mode {(_flyEnabled ? "enabled" : "disabled")}.");
		}

		if (!_flyEnabled || !TryGetPlayerState(out SolventState state, out _))
		{
			return;
		}

		Vector2 input = Vector2.zero;
		if (Input.GetKey(KeyCode.LeftArrow))
		{
			input.x -= 1f;
		}
		if (Input.GetKey(KeyCode.RightArrow))
		{
			input.x += 1f;
		}
		if (Input.GetKey(KeyCode.UpArrow))
		{
			input.y += 1f;
		}
		if (Input.GetKey(KeyCode.DownArrow))
		{
			input.y -= 1f;
		}

		if (input.sqrMagnitude > 1f)
		{
			input.Normalize();
		}

		float speed = FlySpeed * (Input.GetKey(KeyCode.LeftControl) ? FlyFastMultiplier : 1f);
		Vector2 delta = input * speed * Time.unscaledDeltaTime;

		state.Storage.Velocity = Vector2.zero;
		state.Storage.VelocityUpdateOffset = Vector2.zero;
		state.Storage.PositionUpdateOffset = Vector2.zero;
		if (delta != Vector2.zero)
		{
			state.Position = state.Position + delta;
		}
	}

	private void UpdateAngleText()
	{
		if (_angleText == null)
		{
			return;
		}

		if (!_playerReady || !_isCharging)
		{
			_angleText.text = "--";
			return;
		}

		_angleText.text = $"{_launchAngleDegrees:0}°";
	}

	private static float ComputeLaunchAngleDegrees(Vector2 velocity, int facing)
	{
		if (velocity.sqrMagnitude <= 0.0001f)
		{
			return 0f;
		}

		return Mathf.Clamp(Mathf.Atan2(Mathf.Abs(velocity.y), Mathf.Abs(velocity.x)) * Mathf.Rad2Deg, 0f, 90f);
	}

	private void UpdateChargeTicks()
	{
		if (_chargeTicks == null || _maxCharge <= 0f)
		{
			return;
		}

		for (int i = 0; i < _chargeTicks.Length; i++)
		{
			RectTransform tick = _chargeTicks[i];
			if (tick == null)
			{
				continue;
			}

			float x = ChargeFramePadding + BarWidth * Mathf.Clamp01(ChargeTickFrames[i] / _maxCharge) - TickWidth * 1.125f;
			tick.anchoredPosition = new Vector2(x, -ChargeFramePadding * 0.5f);
		}
	}

	private static GameObject MakeRect(string name, RectTransform parent, Vector2 pos, Vector2 size)
	{
		var go = new GameObject(name);
		go.transform.SetParent(parent, false);
		var rt = go.AddComponent<RectTransform>();
		rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
		rt.anchoredPosition = pos;
		rt.sizeDelta = size;
		return go;
	}

	// ── Physics helpers ───────────────────────────────────────────────

	private static bool TryGetPlayerState(out SolventState state, out string diag)
	{
		state = null;
		if (!JKQ.IsInitialized) { diag = "JKQ not init"; return false; }
		if (!JKQ.HasPlayer)     { diag = "no player";    return false; }
		if (JKQ.Player == null) { diag = "player null";  return false; }
		state = JKQ.Player.State;
		if (state == null)      { diag = "state null";   return false; }
		diag = "ok";
		return true;
	}

	private static JumpNeuronHelper.IJumpConfig ResolveShieldJumpConfig(SolventState s)
		=> PlatformMaterialConfig.Get(PlatformMaterialConfig.GetMaterial(s)).ShieldJumpConfig;

	private static int GetMaxPrecharge(int tag, SolventState s)
		=> tag == 39 ? s.Storage.EquipState.GetConfig().LandingFrames : 0;

	private static float ComputeChargeRatio(SolventState s, float max, float maxPre)
	{
		float timeMultiplier = GetTimeMultiplier(s);
		float cur = s.Storage.Tick + timeMultiplier;
		float pre = s.Storage.Jump.Duration * timeMultiplier - cur;
		if (pre > maxPre) pre = maxPre;
		return (cur + pre) / max;
	}

	private static float GetTimeMultiplier(SolventState state)
	{
		if (TimeMultiplierProperty == null)
		{
			return 1f;
		}

		object value = TimeMultiplierProperty.GetValue(state, null);
		return value is float result ? result : 1f;
	}

	private static Vector2 ComputePreviewVelocity(SolventState s, JumpNeuronHelper.IJumpConfig cfg, float charge)
	{
		Vector2 v = cfg.GetJumpVelocity(s, charge);
		if (v.x != 0f)
		{
			float cx = s.Storage.Velocity.x, mx = Mathf.Abs(v.x);
			v.x = Mathf.Clamp(cx + v.x, -mx, mx) - cx;
		}
		float ix = s.Storage.Velocity.x;
		if (s.Storage.IsOnGround)
			ix -= VectorHelper.RejectOnNormal(Vector2.down * PhysicsHelper.GetGravity(s), s.Storage.GroundNormal).x;
		if (Mathf.Abs(ix) > 0.1f) v.x += ix;
		return v * FrameRateFixCounteract;
	}

	private static Vector2 ComputeRightFacing(SolventState s, JumpNeuronHelper.IJumpConfig cfg, float charge)
	{
		int os = s.Storage.ScaleX; Vector2 ov = s.Storage.Velocity;
		try
		{
			s.Storage.ScaleX = 1;
			s.Storage.Velocity = new Vector2(Mathf.Abs(ov.x), ov.y);
			return ComputePreviewVelocity(s, cfg, charge);
		}
		finally { s.Storage.ScaleX = os; s.Storage.Velocity = ov; }
	}
}
