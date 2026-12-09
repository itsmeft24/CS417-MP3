using UnityEditor;
using UnityEngine;

/// <summary>
/// Custom Inspector for SatoruDomainExpansionController allowing full in-Editor and Prefab Stage
/// previewing of the cast + idle animation (Play, Pause, Reset, and live Timeline Scrubber).
/// </summary>
[CustomEditor(typeof(SatoruDomainExpansionController))]
public class SatoruDomainExpansionControllerEditor : Editor
{
    private bool _previewPlaying;
    private float _previewTime;
    private double _lastEditorTime;
    private float _previewMaxTime = 12f;

    private void OnEnable()
    {
        _previewPlaying = false;
        _previewTime = 0f;
        EditorApplication.update += OnEditorUpdate;
    }

    private void OnDisable()
    {
        EditorApplication.update -= OnEditorUpdate;
        if (!Application.isPlaying && target is SatoruDomainExpansionController ctrl && ctrl != null)
        {
            ctrl.RestoreAuthoredState();
            SceneView.RepaintAll();
        }
    }

    private void OnEditorUpdate()
    {
        if (Application.isPlaying || !_previewPlaying)
            return;

        if (!(target is SatoruDomainExpansionController ctrl) || ctrl == null)
        {
            _previewPlaying = false;
            return;
        }

        double now = EditorApplication.timeSinceStartup;
        float dt = Mathf.Clamp((float)(now - _lastEditorTime), 0f, 0.1f);
        _lastEditorTime = now;

        _previewTime += dt;
        ctrl.EvaluateAtTime(_previewTime);
        SceneView.RepaintAll();
        Repaint();
    }

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        var ctrl = (SatoruDomainExpansionController)target;

        EditorGUILayout.Space(10);
        EditorGUILayout.LabelField("Editor Animation Preview", EditorStyles.boldLabel);

        using (new EditorGUI.DisabledScope(Application.isPlaying))
        {
            // Phase status readout
            string phase;
            if (_previewTime <= 0.001f && !_previewPlaying)
                phase = "Authored / Ready";
            else if (_previewTime < ctrl.whiteExpandDuration)
                phase = $"Phase 1: White Circle Expansion ({_previewTime:F2}s / {ctrl.whiteExpandDuration:F2}s)";
            else if (_previewTime < ctrl.CastTotalDuration)
                phase = $"Phase 2: Nebula & Mesh Fade-In ({_previewTime:F2}s / {ctrl.CastTotalDuration:F2}s)";
            else
                phase = $"Phase 3: Idle Roll & Nebula Scroll ({_previewTime:F2}s)";

            EditorGUILayout.HelpBox(phase, MessageType.Info);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(_previewPlaying ? "Pause" : "Play Preview"))
            {
                if (!_previewPlaying)
                {
                    ctrl.CaptureBaseRotations();
                    _lastEditorTime = EditorApplication.timeSinceStartup;
                    _previewPlaying = true;
                    ctrl.EvaluateAtTime(_previewTime);
                    SceneView.RepaintAll();
                }
                else
                {
                    _previewPlaying = false;
                }
            }

            if (GUILayout.Button("Restart (t=0)"))
            {
                ctrl.CaptureBaseRotations();
                _previewTime = 0f;
                _lastEditorTime = EditorApplication.timeSinceStartup;
                _previewPlaying = true;
                ctrl.EvaluateAtTime(0f);
                SceneView.RepaintAll();
            }

            if (GUILayout.Button("Stop & Restore"))
            {
                _previewPlaying = false;
                _previewTime = 0f;
                ctrl.RestoreAuthoredState();
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();

            // Live timeline scrubber
            float sliderMax = Mathf.Max(_previewMaxTime, ctrl.CastTotalDuration + 8f);
            EditorGUI.BeginChangeCheck();
            float scrubbed = EditorGUILayout.Slider("Preview Time (s)", _previewTime, 0f, sliderMax);
            if (EditorGUI.EndChangeCheck())
            {
                _previewPlaying = false;
                _previewTime = scrubbed;
                ctrl.CaptureBaseRotations();
                ctrl.EvaluateAtTime(_previewTime);
                SceneView.RepaintAll();
            }
        }
    }
}
