using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Nexile.JKQuest;
using System;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace JKQHelper;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public sealed class Plugin : BaseUnityPlugin
{
	public const string PluginGuid = "com.yourname.jkqhelper";
	public const string PluginName = "JKQ Helper";
	public const string PluginVersion = "1.0.0";

	internal static Plugin Instance { get; private set; }
	internal static ManualLogSource Log => Instance != null ? Instance.Logger : null;

	private static bool _tickFired;
	private static GameObject _immediateOverlay;
	private static GameObject _hudOverlay;
	private static TextMeshProUGUI _hudOverlayText;
	private static bool _beforeRenderLogged;
	private static bool _postRenderLogged;
	private static bool _pipelineRenderLogged;
	private static Material _glMaterial;
	private bool _pluginOnGuiLogged;
	private Texture2D _pluginProbeTexture;
	private GUIStyle _pluginProbeLabelStyle;
	private Harmony _harmony;
	private static GameObject _hudScannerDriver;
	private static bool _isQuitting;
	private static ConfigEntry<bool> _debugShowProbe;

	private static bool DebugShowProbe => _debugShowProbe?.Value ?? false;

	private void Awake()
	{
		Instance = this;
		_isQuitting = false;
		UnityEngine.Object.DontDestroyOnLoad(gameObject);
		_debugShowProbe = Config.Bind("Debug", "ShowProbe", false, "Show centered red debug probe overlays used to verify the UI render path.");
		Logger.LogInfo("Awake started.");
		Logger.LogInfo($"Plugin host marked DontDestroyOnLoad: {gameObject.name}");
		Logger.LogInfo($"Debug.ShowProbe={DebugShowProbe}");

		_harmony = new Harmony(PluginGuid);
		TryPatch(typeof(JKQManager), "Awake",  nameof(JKQMgrAwakePrefix),  nameof(JKQMgrAwakePostfix));
		TryPatch(typeof(JKQManager), "Update", nameof(JKQMgrUpdatePrefix), null);
		TryPatch(typeof(ScreenFader), "FadeOut", nameof(ScreenFaderFadeOutPrefix), null);

		SceneManager.sceneLoaded += OnSceneLoadedStatic;
		SceneManager.activeSceneChanged += OnActiveSceneChangedStatic;
		Application.onBeforeRender += OnBeforeRenderStatic;
		Camera.onPostRender += OnCameraPostRenderStatic;
		RenderPipelineManager.endCameraRendering += OnEndCameraRenderingStatic;
		if (DebugShowProbe)
		{
			EnsureImmediateOverlay("Plugin.Awake");
			EnsureHudOverlay("Plugin.Awake");
			EnsureHudScannerDriver("Plugin.Awake");
		}
		InjectPlayerLoop();
		Logger.LogInfo("JumpHelper 注入成功！");
	}

	private void OnDestroy()
	{
		Logger.LogInfo($"Plugin.OnDestroy called. isPlaying={Application.isPlaying}, isQuitting={_isQuitting}");
		if (Application.isPlaying && !_isQuitting)
		{
			Logger.LogWarning("Plugin host was destroyed during scene flow. Keeping static hooks alive and recreating scanner.");
			if (DebugShowProbe)
			{
				EnsureHudScannerDriver("Plugin.OnDestroy recovery");
			}
			return;
		}

		SceneManager.sceneLoaded -= OnSceneLoadedStatic;
		SceneManager.activeSceneChanged -= OnActiveSceneChangedStatic;
		Application.onBeforeRender -= OnBeforeRenderStatic;
		Camera.onPostRender -= OnCameraPostRenderStatic;
		RenderPipelineManager.endCameraRendering -= OnEndCameraRenderingStatic;
		_harmony?.UnpatchSelf();
		RemovePlayerLoop();
		if (_pluginProbeTexture != null)
		{
			Destroy(_pluginProbeTexture);
			_pluginProbeTexture = null;
		}
		if (_glMaterial != null)
		{
			Destroy(_glMaterial);
			_glMaterial = null;
		}
		if (_hudOverlay != null && !_hudOverlay.Equals(null))
		{
			Destroy(_hudOverlay);
			_hudOverlay = null;
			_hudOverlayText = null;
		}
		if (Instance == this) Instance = null;
	}

	private void OnApplicationQuit()
	{
		_isQuitting = true;
		Logger.LogInfo("Application quitting.");
	}

	private static void OnSceneLoadedStatic(Scene scene, LoadSceneMode mode)
	{
		Debug.Log($"[JKQHelper] Scene loaded event: {scene.name} ({mode})");
		if (DebugShowProbe)
		{
			RecreateImmediateOverlay("SceneManager.sceneLoaded");
			EnsureHudOverlay("SceneManager.sceneLoaded");
			EnsureHudScannerDriver("SceneManager.sceneLoaded");
		}
	}

	private static void OnActiveSceneChangedStatic(Scene previous, Scene current)
	{
		Debug.Log($"[JKQHelper] Active scene changed: {previous.name} -> {current.name}");
		if (DebugShowProbe)
		{
			RecreateImmediateOverlay("SceneManager.activeSceneChanged");
			EnsureHudOverlay("SceneManager.activeSceneChanged");
			EnsureHudScannerDriver("SceneManager.activeSceneChanged");
		}
	}

	private static void OnBeforeRenderStatic()
	{
		if (!_beforeRenderLogged)
		{
			_beforeRenderLogged = true;
			Debug.Log($"[JKQHelper] onBeforeRender fired. Screen={Screen.width}x{Screen.height}");
		}

		if (DebugShowProbe)
		{
			EnsureImmediateOverlay("Application.onBeforeRender");
		}
	}

	private static void OnCameraPostRenderStatic(Camera camera)
	{
		if (!_postRenderLogged)
		{
			_postRenderLogged = true;
			Debug.Log($"[JKQHelper] Camera.onPostRender fired. Camera={camera?.name}, Screen={Screen.width}x{Screen.height}");
		}

		DrawGlProbe();
	}

	private static void OnEndCameraRenderingStatic(ScriptableRenderContext context, Camera camera)
	{
		if (!_pipelineRenderLogged)
		{
			_pipelineRenderLogged = true;
			Debug.Log($"[JKQHelper] RenderPipelineManager.endCameraRendering fired. Camera={camera?.name}, Screen={Screen.width}x{Screen.height}");
		}

		DrawGlProbe();
	}

	private static void DrawGlProbe()
	{
		if (!DebugShowProbe)
		{
			return;
		}

		if (_glMaterial == null)
		{
			Shader shader = Shader.Find("Hidden/Internal-Colored");
			if (shader == null)
			{
				Debug.Log("[JKQHelper] Hidden/Internal-Colored shader not found.");
				return;
			}

			_glMaterial = new Material(shader)
			{
				hideFlags = HideFlags.HideAndDontSave
			};
			_glMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
			_glMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
			_glMaterial.SetInt("_Cull", (int)CullMode.Off);
			_glMaterial.SetInt("_ZWrite", 0);
		}

		_glMaterial.SetPass(0);
		GL.PushMatrix();
		GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);
		float x = Screen.width * 0.5f - 360f;
		float y = Screen.height * 0.5f - 110f;
		float w = 720f;
		float h = 220f;
		GL.Begin(GL.QUADS);
		GL.Color(new Color(1f, 0f, 0f, 0.72f));
		GL.Vertex3(x, y, 0f);
		GL.Vertex3(x + w, y, 0f);
		GL.Vertex3(x + w, y + h, 0f);
		GL.Vertex3(x, y + h, 0f);
		GL.End();
		GL.PopMatrix();
	}

	private static void RecreateImmediateOverlay(string reason)
	{
		if (!DebugShowProbe)
		{
			DestroyImmediateOverlay();
			return;
		}

		if (_immediateOverlay != null && !_immediateOverlay.Equals(null))
		{
			UnityEngine.Object.Destroy(_immediateOverlay);
		}
		_immediateOverlay = null;
		EnsureImmediateOverlay(reason);
	}

	private static void EnsureImmediateOverlay(string reason)
	{
		if (!DebugShowProbe)
		{
			DestroyImmediateOverlay();
			return;
		}

		if (_immediateOverlay != null && _immediateOverlay.Equals(null))
		{
			_immediateOverlay = null;
		}

		if (_immediateOverlay != null)
		{
			return;
		}

		_immediateOverlay = new GameObject("JKQHelper_ImmediateOverlay");
		UnityEngine.Object.DontDestroyOnLoad(_immediateOverlay);

		Canvas canvas = _immediateOverlay.AddComponent<Canvas>();
		canvas.renderMode = RenderMode.ScreenSpaceOverlay;
		canvas.sortingOrder = 32767;

		CanvasScaler scaler = _immediateOverlay.AddComponent<CanvasScaler>();
		scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
		scaler.scaleFactor = 1f;

		_immediateOverlay.AddComponent<GraphicRaycaster>();

		GameObject panel = new GameObject("ProbePanel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
		panel.transform.SetParent(_immediateOverlay.transform, false);
		RectTransform rect = panel.GetComponent<RectTransform>();
		rect.anchorMin = new Vector2(0.5f, 0.5f);
		rect.anchorMax = new Vector2(0.5f, 0.5f);
		rect.pivot = new Vector2(0.5f, 0.5f);
		rect.anchoredPosition = Vector2.zero;
		rect.sizeDelta = new Vector2(720f, 220f);
		panel.GetComponent<Image>().color = new Color(1f, 0f, 0f, 0.78f);

		GameObject textObject = new GameObject("ProbeText", typeof(RectTransform));
		textObject.transform.SetParent(panel.transform, false);
		RectTransform textRect = textObject.GetComponent<RectTransform>();
		textRect.anchorMin = Vector2.zero;
		textRect.anchorMax = Vector2.one;
		textRect.offsetMin = Vector2.zero;
		textRect.offsetMax = Vector2.zero;

		TextMeshProUGUI text = textObject.AddComponent<TextMeshProUGUI>();
		text.text = "JKQHelper Immediate Overlay\n" + reason;
		text.fontSize = 42f;
		text.alignment = TextAlignmentOptions.Center;
		text.color = Color.white;
		text.enableWordWrapping = false;

		Canvas.ForceUpdateCanvases();
		Debug.Log($"[JKQHelper] Immediate overlay created. Reason: {reason}, Screen={Screen.width}x{Screen.height}");
	}

	private static void DestroyImmediateOverlay()
	{
		if (_immediateOverlay != null && !_immediateOverlay.Equals(null))
		{
			UnityEngine.Object.Destroy(_immediateOverlay);
		}
		_immediateOverlay = null;
	}

	private static void EnsureHudScannerDriver(string reason)
	{
		if (!DebugShowProbe)
		{
			return;
		}

		if (_hudScannerDriver != null && _hudScannerDriver.Equals(null))
		{
			_hudScannerDriver = null;
		}

		if (_hudScannerDriver != null)
		{
			return;
		}

		_hudScannerDriver = new GameObject("JKQHelper_HudScannerDriver");
		UnityEngine.Object.DontDestroyOnLoad(_hudScannerDriver);
		_hudScannerDriver.AddComponent<HudScannerDriver>();
		Debug.Log($"[JKQHelper] HUD scanner driver created. Reason: {reason}");
	}

	private sealed class HudScannerDriver : MonoBehaviour
	{
		private int _attempts;
		private float _nextScanTime;

		private void Awake()
		{
			DontDestroyOnLoad(gameObject);
			Debug.Log("[JKQHelper] HudScannerDriver.Awake");
		}

		private void OnEnable()
		{
			Debug.Log("[JKQHelper] HudScannerDriver.OnEnable");
			_nextScanTime = 0f;
		}

		private void Update()
		{
			if (Time.realtimeSinceStartup < _nextScanTime)
			{
				return;
			}

			_attempts++;
			Debug.Log($"[JKQHelper] HudScannerDriver.Update attempt {_attempts}. TimeScale={Time.timeScale}, Screen={Screen.width}x{Screen.height}");
			EnsureHudOverlay($"HudScannerDriver.Update attempt {_attempts}");
			_nextScanTime = Time.realtimeSinceStartup + (_hudOverlay == null ? 0.5f : 1.5f);
		}

		private void OnDestroy()
		{
			Debug.Log("[JKQHelper] HudScannerDriver.OnDestroy");
			if (_hudScannerDriver == gameObject)
			{
				_hudScannerDriver = null;
			}
		}
	}

	private static void EnsureHudOverlay(string reason)
	{
		if (!DebugShowProbe)
		{
			DestroyHudOverlay();
			return;
		}

		if (_hudOverlay != null && _hudOverlay.Equals(null))
		{
			_hudOverlay = null;
			_hudOverlayText = null;
		}

		PlayerStatsUI playerStats = UnityEngine.Object.FindObjectOfType<PlayerStatsUI>(true);
		Canvas hudCanvas = null;
		string targetDescription = null;
		if (playerStats != null)
		{
			hudCanvas = playerStats.GetComponentInParent<Canvas>(true);
			targetDescription = "PlayerStatsUI=" + GetHierarchyPath(playerStats.transform);
			if (hudCanvas == null)
			{
				Debug.Log($"[JKQHelper] PlayerStatsUI found but has no parent Canvas. Reason: {reason}. {targetDescription}");
				return;
			}
		}
		else
		{
			hudCanvas = FindBestGameCanvas();
			targetDescription = "fallback canvas search";
			if (hudCanvas == null)
			{
				Debug.Log($"[JKQHelper] No game Canvas found yet. Reason: {reason}. Canvases: {GetCanvasSummary()}");
				return;
			}
			Debug.Log($"[JKQHelper] PlayerStatsUI not found; using fallback Canvas. Reason: {reason}. Canvas={GetHierarchyPath(hudCanvas.transform)}");
		}

		if (!hudCanvas.enabled)
		{
			hudCanvas.enabled = true;
			Debug.Log($"[JKQHelper] Re-enabled HUD Canvas disabled by game flow: {GetHierarchyPath(hudCanvas.transform)}");
		}

		GameObject hudRoot = hudCanvas.gameObject;
		if (!hudRoot.activeInHierarchy)
		{
			Debug.Log($"[JKQHelper] HUD Canvas root is inactive, cannot show child yet. Reason: {reason}. Canvas={GetHierarchyPath(hudCanvas.transform)}");
			return;
		}

		if (_hudOverlay == null)
		{
			_hudOverlay = new GameObject("JKQHelper_HudProbe", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
			_hudOverlay.transform.SetParent(hudCanvas.transform, false);

			RectTransform rect = _hudOverlay.GetComponent<RectTransform>();
			rect.anchorMin = new Vector2(0.5f, 0.5f);
			rect.anchorMax = new Vector2(0.5f, 0.5f);
			rect.pivot = new Vector2(0.5f, 0.5f);
			rect.anchoredPosition = Vector2.zero;
			rect.sizeDelta = new Vector2(820f, 260f);

			Image image = _hudOverlay.GetComponent<Image>();
			image.color = new Color(1f, 0f, 0f, 0.82f);
			image.raycastTarget = false;

			GameObject textObject = new GameObject("Text", typeof(RectTransform));
			textObject.transform.SetParent(_hudOverlay.transform, false);
			RectTransform textRect = textObject.GetComponent<RectTransform>();
			textRect.anchorMin = Vector2.zero;
			textRect.anchorMax = Vector2.one;
			textRect.offsetMin = new Vector2(24f, 16f);
			textRect.offsetMax = new Vector2(-24f, -16f);

			_hudOverlayText = textObject.AddComponent<TextMeshProUGUI>();
			_hudOverlayText.fontSize = 42f;
			_hudOverlayText.alignment = TextAlignmentOptions.Center;
			_hudOverlayText.color = Color.white;
			_hudOverlayText.enableWordWrapping = false;
			_hudOverlayText.raycastTarget = false;

			Debug.Log($"[JKQHelper] HUD overlay attached. Reason: {reason}. Canvas={GetHierarchyPath(hudCanvas.transform)}, {targetDescription}, Screen={Screen.width}x{Screen.height}");
		}
		else if (_hudOverlay.transform.parent != hudCanvas.transform)
		{
			_hudOverlay.transform.SetParent(hudCanvas.transform, false);
			Debug.Log($"[JKQHelper] HUD overlay re-parented. Reason: {reason}. Canvas={GetHierarchyPath(hudCanvas.transform)}");
		}

		_hudOverlay.SetActive(true);
		_hudOverlay.transform.SetAsLastSibling();
		if (_hudOverlayText != null)
		{
			_hudOverlayText.text = "JKQHelper HUD Canvas Probe\n" + reason + "\n" + GetHierarchyPath(hudCanvas.transform);
		}
		Canvas.ForceUpdateCanvases();
	}

	private static void DestroyHudOverlay()
	{
		if (_hudOverlay != null && !_hudOverlay.Equals(null))
		{
			UnityEngine.Object.Destroy(_hudOverlay);
		}
		_hudOverlay = null;
		_hudOverlayText = null;
	}

	private static Canvas FindBestGameCanvas()
	{
		Canvas[] canvases = UnityEngine.Object.FindObjectsOfType<Canvas>(true);
		Canvas inactiveCandidate = null;
		foreach (Canvas canvas in canvases)
		{
			if (canvas == null || canvas.name.StartsWith("JKQHelper_"))
			{
				continue;
			}

			string path = GetHierarchyPath(canvas.transform);
			if (path.Contains("JKQHelper_"))
			{
				continue;
			}

			if (canvas.gameObject.activeInHierarchy)
			{
				return canvas;
			}

			inactiveCandidate ??= canvas;
		}
		return inactiveCandidate;
	}

	private static string GetCanvasSummary()
	{
		Canvas[] canvases = UnityEngine.Object.FindObjectsOfType<Canvas>(true);
		if (canvases.Length == 0)
		{
			return "<none>";
		}

		int count = Math.Min(canvases.Length, 8);
		string[] names = new string[count];
		for (int i = 0; i < count; i++)
		{
			Canvas canvas = canvases[i];
			names[i] = $"{canvas.name}(enabled={canvas.enabled}, active={canvas.gameObject.activeInHierarchy}, order={canvas.sortingOrder})";
		}
		return string.Join("; ", names);
	}

	private static string GetHierarchyPath(Transform transform)
	{
		if (transform == null)
		{
			return "<null>";
		}

		string path = transform.name;
		while (transform.parent != null)
		{
			transform = transform.parent;
			path = transform.name + "/" + path;
		}
		return path;
	}

	private void OnGUI()
	{
		if (!DebugShowProbe)
		{
			return;
		}

		if (!_pluginOnGuiLogged)
		{
			_pluginOnGuiLogged = true;
			Logger.LogInfo("Plugin.OnGUI fired.");
		}

		if (_pluginProbeTexture == null)
		{
			_pluginProbeTexture = new Texture2D(1, 1);
			_pluginProbeTexture.SetPixel(0, 0, new Color(1f, 0f, 0f, 0.72f));
			_pluginProbeTexture.Apply();
		}

		if (_pluginProbeLabelStyle == null)
		{
			_pluginProbeLabelStyle = new GUIStyle(GUI.skin.label)
			{
				fontSize = 24,
				fontStyle = FontStyle.Bold,
				alignment = TextAnchor.MiddleCenter,
				normal = { textColor = Color.white }
			};
		}

		Rect rect = new Rect(Screen.width * 0.5f - 260f, Screen.height * 0.5f - 80f, 520f, 160f);
		GUI.DrawTexture(rect, _pluginProbeTexture, ScaleMode.StretchToFill);
		GUI.Label(rect, "JKQHelper Plugin.OnGUI", _pluginProbeLabelStyle);
	}

	// ── Harmony (diagnostic only — may not fire in this game) ─────────

	private void TryPatch(System.Type type, string method, string pre, string post)
	{
		MethodInfo target = AccessTools.Method(type, method);
		if (target == null) { Logger.LogWarning($"Can't find {type.Name}.{method}"); return; }
		HarmonyMethod p = pre  != null ? new HarmonyMethod(AccessTools.Method(typeof(Plugin), pre))  : null;
		HarmonyMethod x = post != null ? new HarmonyMethod(AccessTools.Method(typeof(Plugin), post)) : null;
		_harmony.Patch(target, prefix: p, postfix: x);
		Logger.LogInfo($"Patched {type.Name}.{method}");
	}

	private static void JKQMgrAwakePrefix() => Debug.Log("[JKQHelper] JKQManager.Awake PREFIX!");
	private static void JKQMgrAwakePostfix()
	{
		Debug.Log("[JKQHelper] JKQManager.Awake POSTFIX! Re-injecting loop.");
		InjectPlayerLoop();
	}
	private static bool _updateLogged;
	private static void JKQMgrUpdatePrefix() { if (!_updateLogged) { _updateLogged = true; Debug.Log("[JKQHelper] JKQManager.Update PREFIX!"); } }

	private static bool _screenFaderLogged;
	private static void ScreenFaderFadeOutPrefix(ref Action OnFadedOutAction2)
	{
		if (!_screenFaderLogged)
		{
			_screenFaderLogged = true;
			Debug.Log("[JKQHelper] ScreenFader.FadeOut PREFIX. Will attach HUD overlay after fade out.");
		}

		Action previous = OnFadedOutAction2;
		OnFadedOutAction2 = () =>
		{
			previous?.Invoke();
			if (DebugShowProbe)
			{
				EnsureHudOverlay("ScreenFader.FadeOut completed");
			}
		};
	}

	// ── PlayerLoop injection ──────────────────────────────────────────

	internal static void InjectPlayerLoop()
	{
		PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
		RemoveSystem(ref loop, typeof(Plugin));

		// Must be inside the Update phase — root-level updateDelegate is not called in Unity 2021
		if (!TryInsertIntoUpdate(ref loop))
		{
			Debug.Log("[JKQHelper] TryInsertIntoUpdate failed — falling back to ScriptRunBehaviourUpdate search.");
			TryInsertIntoAny(ref loop, "ScriptRunBehaviourUpdate");
		}

		PlayerLoop.SetPlayerLoop(loop);
		PlayerLoopSystem verifyLoop = PlayerLoop.GetCurrentPlayerLoop();
		Debug.Log($"[JKQHelper] PlayerLoop injected. Contains marker: {ContainsSystem(verifyLoop, typeof(Plugin))}");
	}

	private static bool TryInsertIntoUpdate(ref PlayerLoopSystem root)
	{
		if (root.subSystemList == null) return false;
		for (int i = 0; i < root.subSystemList.Length; i++)
		{
			string name = root.subSystemList[i].type?.Name ?? "";
			if (name == "Update")
			{
				ref PlayerLoopSystem us = ref root.subSystemList[i];
				var old = us.subSystemList ?? System.Array.Empty<PlayerLoopSystem>();
				var n = new PlayerLoopSystem[old.Length + 1];
				old.CopyTo(n, 0);
				n[old.Length] = new PlayerLoopSystem { type = typeof(Plugin), updateDelegate = OnPlayerLoopTick };
				us.subSystemList = n;
				return true;
			}
			if (TryInsertIntoUpdate(ref root.subSystemList[i])) return true;
		}
		return false;
	}

	private static bool TryInsertIntoAny(ref PlayerLoopSystem root, string typeName)
	{
		if (root.subSystemList == null) return false;
		for (int i = 0; i < root.subSystemList.Length; i++)
		{
			if ((root.subSystemList[i].type?.Name ?? "") == typeName)
			{
				ref PlayerLoopSystem us = ref root.subSystemList[i];
				var old = us.subSystemList ?? System.Array.Empty<PlayerLoopSystem>();
				var n = new PlayerLoopSystem[old.Length + 1];
				old.CopyTo(n, 0);
				n[old.Length] = new PlayerLoopSystem { type = typeof(Plugin), updateDelegate = OnPlayerLoopTick };
				us.subSystemList = n;
				return true;
			}
			if (TryInsertIntoAny(ref root.subSystemList[i], typeName)) return true;
		}
		return false;
	}

	private static void RemovePlayerLoop()
	{
		var loop = PlayerLoop.GetCurrentPlayerLoop();
		RemoveSystem(ref loop, typeof(Plugin));
		PlayerLoop.SetPlayerLoop(loop);
	}

	private static void RemoveSystem(ref PlayerLoopSystem root, System.Type marker)
	{
		if (root.subSystemList == null) return;
		var list = new System.Collections.Generic.List<PlayerLoopSystem>();
		foreach (var s in root.subSystemList)
		{
			if (s.type == marker) continue;
			var copy = s;
			RemoveSystem(ref copy, marker);
			list.Add(copy);
		}
		root.subSystemList = list.ToArray();
	}

	private static bool ContainsSystem(PlayerLoopSystem root, System.Type marker)
	{
		if (root.type == marker) return true;
		if (root.subSystemList == null) return false;
		foreach (var s in root.subSystemList)
		{
			if (ContainsSystem(s, marker)) return true;
		}
		return false;
	}

	// ── PlayerLoop tick ───────────────────────────────────────────────

	private static void OnPlayerLoopTick()
	{
		if (!_tickFired)
		{
			_tickFired = true;
			Debug.Log($"[JKQHelper] First tick! Screen={Screen.width}x{Screen.height}");

			// Create OverlayBehaviour from within the PlayerLoop (game is running)
			var go = new GameObject("JKQHelper_Overlay");
			UnityEngine.Object.DontDestroyOnLoad(go);
			go.AddComponent<OverlayBehaviour>();
			Debug.Log("[JKQHelper] OverlayBehaviour created from PlayerLoop tick.");

			// Re-inject so we survive at least 1 more frame
			// (JKQManager.Awake may clear the loop later this frame)
			InjectPlayerLoop();
		}
	}
}
