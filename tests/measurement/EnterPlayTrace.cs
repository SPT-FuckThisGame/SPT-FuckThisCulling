if (EditorApplication.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode) return "Play Mode already active/pending; no duplicate request.";
if (EditorApplication.isCompiling || EditorApplication.isUpdating) return "Editor busy; no request.";
if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().path != "Assets/Scenes/MainScene.unity") throw new InvalidOperationException("Unexpected active scene.");
if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty) throw new InvalidOperationException("Scene dirty; no request.");
var gameView = typeof(EditorApplication).Assembly.GetType("UnityEditor.GameView", true);
EditorWindow.GetWindow(gameView).Focus();
EditorApplication.isPaused=false;EditorApplication.isPlaying = true;
return "Direct Play Mode requested; pending=" + EditorApplication.isPlayingOrWillChangePlaymode;
