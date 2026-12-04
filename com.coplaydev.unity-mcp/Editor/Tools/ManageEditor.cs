using System;
using System.Threading.Tasks;
using MCPForUnity.Editor.Helpers;
using MCPForUnity.Editor.Services;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditorInternal; // Required for tag management
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MCPForUnity.Editor.Tools
{
    /// <summary>
    /// Handles editor control actions including play mode control, tool selection,
    /// and tag/layer management. For reading editor state, use MCP resources instead.
    /// </summary>
    [McpForUnityTool("manage_editor", AutoRegister = false)]
    public static class ManageEditor
    {
        // Constant for starting user layer index
        private const int FirstUserLayerIndex = 8;

        // Constant for total layer count
        private const int TotalLayerCount = 32;

        /// <summary>
        /// Main handler for editor management actions.
        /// </summary>
        public static async Task<object> HandleCommand(JObject @params)
        {
            // Step 1: Null parameter guard (consistent across all tools)
            if (@params == null)
            {
                return new ErrorResponse("Parameters cannot be null.");
            }

            // Step 2: Wrap parameters
            var p = new ToolParams(@params);

            // Step 3: Extract and validate required parameters
            var actionResult = p.GetRequired("action");
            if (!actionResult.IsSuccess)
            {
                return new ErrorResponse(actionResult.ErrorMessage);
            }
            string action = actionResult.Value.ToLowerInvariant();

            // Parameters for specific actions
            string tagName = p.Get("tagName");
            string layerName = p.Get("layerName");
            // Route action
            switch (action)
            {
                // Play Mode Control
                case "play":
                    return HandlePlay(p);
                case "pause":
                    try
                    {
                        if (EditorApplication.isPlaying)
                        {
                            EditorApplication.isPaused = !EditorApplication.isPaused;
                            return new SuccessResponse(
                                EditorApplication.isPaused ? "Game paused." : "Game resumed."
                            );
                        }
                        return new ErrorResponse("Cannot pause/resume: Not in play mode.");
                    }
                    catch (Exception e)
                    {
                        return new ErrorResponse($"Error pausing/resuming game: {e.Message}");
                    }
                case "stop":
                    return HandleStop();

                // Background Tick & Play State Verification
                case "autotick":
                case "set_autotick":
                    return HandleAutoTick(p);
                case "play_state":
                    return GetPlayState();
                case "wait_frames":
                {
                    int frames = p.GetInt("frames") ?? p.GetInt("count") ?? p.GetInt("minFrames") ?? 1;
                    float? timeoutMs = p.GetFloat("timeoutMs");
                    float timeoutSeconds = p.GetFloat("timeoutSeconds")
                        ?? (timeoutMs.HasValue ? timeoutMs.Value / 1000f : (float?)null)
                        ?? 10.0f;
                    bool requirePlaying = p.GetBool("requirePlaying", true);
                    return await WaitForFramesAsync(frames, timeoutSeconds, requirePlaying).ConfigureAwait(true);
                }

                // Tool Control
                case "set_active_tool":
                    var toolNameResult = p.GetRequired("toolName", "'toolName' parameter required for set_active_tool.");
                    if (!toolNameResult.IsSuccess)
                        return new ErrorResponse(toolNameResult.ErrorMessage);
                    return SetActiveTool(toolNameResult.Value);

                // Tag Management
                case "add_tag":
                    var addTagResult = p.GetRequired("tagName", "'tagName' parameter required for add_tag.");
                    if (!addTagResult.IsSuccess)
                        return new ErrorResponse(addTagResult.ErrorMessage);
                    return AddTag(addTagResult.Value);
                case "remove_tag":
                    var removeTagResult = p.GetRequired("tagName", "'tagName' parameter required for remove_tag.");
                    if (!removeTagResult.IsSuccess)
                        return new ErrorResponse(removeTagResult.ErrorMessage);
                    return RemoveTag(removeTagResult.Value);
                // Layer Management
                case "add_layer":
                    var addLayerResult = p.GetRequired("layerName", "'layerName' parameter required for add_layer.");
                    if (!addLayerResult.IsSuccess)
                        return new ErrorResponse(addLayerResult.ErrorMessage);
                    return AddLayer(addLayerResult.Value);
                case "remove_layer":
                    var removeLayerResult = p.GetRequired("layerName", "'layerName' parameter required for remove_layer.");
                    if (!removeLayerResult.IsSuccess)
                        return new ErrorResponse(removeLayerResult.ErrorMessage);
                    return RemoveLayer(removeLayerResult.Value);
                // --- Settings (Example) ---
                // case "set_resolution":
                //     int? width = @params["width"]?.ToObject<int?>();
                //     int? height = @params["height"]?.ToObject<int?>();
                //     if (!width.HasValue || !height.HasValue) return new ErrorResponse("'width' and 'height' parameters required.");
                //     return SetGameViewResolution(width.Value, height.Value);
                // case "set_quality":
                //     // Handle string name or int index
                //     return SetQualityLevel(@params["qualityLevel"]);

                // Package Deployment
                case "deploy_package":
                    return DeployPackage();
                case "restore_package":
                    return RestorePackage();

                // Undo/Redo
                case "undo":
                {
                    string groupName = Undo.GetCurrentGroupName();
                    Undo.PerformUndo();
                    string message = string.IsNullOrEmpty(groupName)
                        ? "Undo performed (stack may be empty)."
                        : $"Undid: {groupName}";
                    if (EditorApplication.isPlaying)
                        message += " Warning: undo during play mode may have unexpected effects.";
                    return new SuccessResponse(message, new
                    {
                        undone_group = string.IsNullOrEmpty(groupName) ? (string)null : groupName,
                        next_group = Undo.GetCurrentGroupName()
                    });
                }
                case "redo":
                {
                    Undo.PerformRedo();
                    string nextGroup = Undo.GetCurrentGroupName();
                    string message = "Redo performed.";
                    if (EditorApplication.isPlaying)
                        message += " Warning: redo during play mode may have unexpected effects.";
                    return new SuccessResponse(message, new
                    {
                        current_group = string.IsNullOrEmpty(nextGroup) ? (string)null : nextGroup
                    });
                }

                default:
                    return new ErrorResponse(
                        $"Unknown action: '{action}'. Supported actions: play, pause, stop, autotick, play_state, wait_frames, set_active_tool, add_tag, remove_tag, add_layer, remove_layer, deploy_package, restore_package, undo, redo. For prefab editing (open/save/close prefab stage), use manage_prefabs. Use MCP resources for reading editor state, project info, tags, layers, selection, windows, prefab stage, and active tool."
                    );
            }
        }

        // --- Play Mode, AutoTick & Verification Methods ---

        private static object HandlePlay(ToolParams p)
        {
            try
            {
                bool enableRunInBackground = p.GetBool("runInBackground", true);
                if (!EditorApplication.isPlaying)
                {
                    if (EditorStateCache.GetActualIsCompiling())
                    {
                        return new ErrorResponse("Cannot enter play mode while scripts are compiling.");
                    }

                    bool? previousRunInBg = null;
                    bool effectiveRunInBg = Application.runInBackground;
                    if (enableRunInBackground)
                    {
                        var (prev, current) = EditorAutoTickService.EnableTemporaryRunInBackground();
                        previousRunInBg = prev;
                        effectiveRunInBg = current;
                    }
                    else
                    {
                        EditorAutoTickService.ClearTemporaryRunInBackgroundFlag();
                    }

                    EditorApplication.isPlaying = true;
                    try { EditorApplication.QueuePlayerLoopUpdate(); } catch { }

                    return new SuccessResponse("Entered play mode.", new
                    {
                        isPlaying = EditorApplication.isPlaying,
                        isPlayingOrWillChangePlaymode = EditorApplication.isPlayingOrWillChangePlaymode,
                        runInBackground = effectiveRunInBg,
                        runInBackgroundOverridden = EditorAutoTickService.IsRunInBackgroundOverridden,
                        previousRunInBackground = previousRunInBg
                    });
                }

                if (enableRunInBackground)
                {
                    EditorAutoTickService.EnableTemporaryRunInBackground();
                }

                return new SuccessResponse("Already in play mode.", new
                {
                    isPlaying = true,
                    isPlayingOrWillChangePlaymode = EditorApplication.isPlayingOrWillChangePlaymode,
                    runInBackground = Application.runInBackground,
                    runInBackgroundOverridden = EditorAutoTickService.IsRunInBackgroundOverridden,
                    previousRunInBackground = EditorAutoTickService.PreviousRunInBackground
                });
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Error entering play mode: {e.Message}");
            }
        }

        private static object HandleStop()
        {
            try
            {
                if (EditorApplication.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    bool wasOverridden = EditorAutoTickService.IsRunInBackgroundOverridden;
                    bool? prevRunInBg = EditorAutoTickService.PreviousRunInBackground;
                    EditorApplication.isPlaying = false;
                    try { EditorApplication.QueuePlayerLoopUpdate(); } catch { }

                    return new SuccessResponse("Exited play mode.", new
                    {
                        isPlaying = EditorApplication.isPlaying,
                        isPlayingOrWillChangePlaymode = EditorApplication.isPlayingOrWillChangePlaymode,
                        runInBackground = prevRunInBg ?? Application.runInBackground,
                        runInBackgroundRestored = wasOverridden,
                        previousRunInBackground = prevRunInBg
                    });
                }

                var (wasRestored, currentBg) = EditorAutoTickService.RestoreRunInBackgroundIfOverridden();
                return new SuccessResponse("Already stopped (not in play mode).", new
                {
                    isPlaying = false,
                    isPlayingOrWillChangePlaymode = false,
                    runInBackground = currentBg,
                    runInBackgroundRestored = wasRestored
                });
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Error stopping play mode: {e.Message}");
            }
        }

        private static object HandleAutoTick(ToolParams p)
        {
            try
            {
                bool enable = p.Has("enable")
                    ? p.GetBool("enable", true)
                    : p.GetBool("enabled", true);
                int intervalMs = p.GetInt("intervalMs") ?? EditorAutoTickService.DefaultIntervalMs;
                bool persist = p.GetBool("persist", true);

                EditorAutoTickService.SetAutoTick(enable, intervalMs, persist);

                string message = EditorAutoTickService.IsEnabled
                    ? $"Autotick enabled (interval={EditorAutoTickService.IntervalMs}ms, persist={EditorAutoTickService.Persist})."
                    : "Autotick disabled.";

                return new SuccessResponse(message, new
                {
                    enabled = EditorAutoTickService.IsEnabled,
                    intervalMs = EditorAutoTickService.IntervalMs,
                    persist = EditorAutoTickService.Persist,
                    pumpCount = EditorAutoTickService.PumpCount,
                    isPlaying = EditorApplication.isPlaying,
                    isFocused = InternalEditorUtility.isApplicationActive,
                    runInBackground = Application.runInBackground
                });
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Error configuring autotick: {e.Message}");
            }
        }

        private static object GetPlayState()
        {
            try
            {
                var activeScene = SceneManager.GetActiveScene();
                return new SuccessResponse("Retrieved play state.", new
                {
                    isPlaying = EditorApplication.isPlaying,
                    isPaused = EditorApplication.isPaused,
                    isPlayingOrWillChangePlaymode = EditorApplication.isPlayingOrWillChangePlaymode,
                    isCompiling = EditorStateCache.GetActualIsCompiling(),
                    isUpdating = EditorApplication.isUpdating,
                    isFocused = InternalEditorUtility.isApplicationActive,
                    frameCount = Time.frameCount,
                    time = Time.time,
                    realtimeSinceStartup = Time.realtimeSinceStartup,
                    timeScale = Time.timeScale,
                    runInBackground = Application.runInBackground,
                    runInBackgroundOverridden = EditorAutoTickService.IsRunInBackgroundOverridden,
                    previousRunInBackground = EditorAutoTickService.PreviousRunInBackground,
                    autotickEnabled = EditorAutoTickService.IsEnabled,
                    autotickIntervalMs = EditorAutoTickService.IntervalMs,
                    autotickPersist = EditorAutoTickService.Persist,
                    autotickPumpCount = EditorAutoTickService.PumpCount,
                    activeScene = new
                    {
                        name = activeScene.name ?? string.Empty,
                        path = string.IsNullOrEmpty(activeScene.path) ? null : activeScene.path
                    }
                });
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Error reading play state: {e.Message}");
            }
        }

        private static Task<object> WaitForFramesAsync(int targetFrames, float timeoutSeconds, bool requirePlaying)
        {
            int resolvedFrames = Mathf.Clamp(targetFrames, 1, 600);
            float resolvedTimeout = Mathf.Clamp(timeoutSeconds, 0.5f, 120.0f);

            if (requirePlaying)
            {
                if (!EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    return Task.FromResult<object>(new ErrorResponse(
                        "Editor is not in Play mode.",
                        new
                        {
                            met = false,
                            timedOut = false,
                            isPlaying = false,
                            isPaused = EditorApplication.isPaused,
                            frameCount = Time.frameCount,
                            framesObserved = 0
                        }));
                }

                if (EditorApplication.isPaused)
                {
                    return Task.FromResult<object>(new ErrorResponse(
                        "Editor is paused in Play mode; frames cannot advance.",
                        new
                        {
                            met = false,
                            timedOut = false,
                            isPlaying = EditorApplication.isPlaying,
                            isPaused = true,
                            frameCount = Time.frameCount,
                            framesObserved = 0
                        }));
                }
            }

            var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var startUtc = DateTime.UtcNow;
            bool armed = !requirePlaying || EditorApplication.isPlaying;
            int startFrame = Time.frameCount;
            int editorTicks = 0;

            EditorApplication.CallbackFunction tick = null;
            AssemblyReloadEvents.AssemblyReloadCallback onBeforeReload = null;

            void Cleanup()
            {
                if (tick != null)
                {
                    EditorApplication.update -= tick;
                }
                if (onBeforeReload != null)
                {
                    AssemblyReloadEvents.beforeAssemblyReload -= onBeforeReload;
                }
            }

            object BuildMetricsPayload(bool met, bool timedOut, int observed, int elapsedMs, bool domainReload = false)
            {
                return new
                {
                    met,
                    timedOut,
                    domainReload,
                    isPlaying = EditorApplication.isPlaying,
                    isPaused = EditorApplication.isPaused,
                    startFrameCount = startFrame,
                    frameCount = Time.frameCount,
                    framesObserved = observed,
                    ticksObserved = editorTicks,
                    elapsedMs,
                    isFocused = InternalEditorUtility.isApplicationActive,
                    runInBackground = Application.runInBackground,
                    autotickEnabled = EditorAutoTickService.IsEnabled
                };
            }

            onBeforeReload = () =>
            {
                Cleanup();
                int observed = armed ? Math.Max(0, Time.frameCount - startFrame) : 0;
                int elapsedMs = (int)Math.Round((DateTime.UtcNow - startUtc).TotalMilliseconds);
                tcs.TrySetResult(new ErrorResponse(
                    "Aborted wait_frames due to domain reload.",
                    BuildMetricsPayload(met: false, timedOut: false, observed: observed, elapsedMs: elapsedMs, domainReload: true)));
            };

            tick = () =>
            {
                try
                {
                    if (tcs.Task.IsCompleted)
                    {
                        Cleanup();
                        return;
                    }

                    editorTicks++;
                    int elapsedMs = (int)Math.Round((DateTime.UtcNow - startUtc).TotalMilliseconds);

                    if (requirePlaying)
                    {
                        if (!armed)
                        {
                            if (EditorApplication.isPlaying)
                            {
                                armed = true;
                                startFrame = Time.frameCount;
                            }
                            else if (!EditorApplication.isPlayingOrWillChangePlaymode)
                            {
                                Cleanup();
                                tcs.TrySetResult(new ErrorResponse(
                                    "Play mode transition ended before entering Play mode.",
                                    BuildMetricsPayload(met: false, timedOut: false, observed: 0, elapsedMs: elapsedMs)));
                                return;
                            }
                        }

                        if (armed)
                        {
                            if (!EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode)
                            {
                                Cleanup();
                                int observed = Math.Max(0, Time.frameCount - startFrame);
                                tcs.TrySetResult(new ErrorResponse(
                                    "Exited Play mode while waiting for frames.",
                                    BuildMetricsPayload(met: false, timedOut: false, observed: observed, elapsedMs: elapsedMs)));
                                return;
                            }

                            if (EditorApplication.isPaused)
                            {
                                Cleanup();
                                int observed = Math.Max(0, Time.frameCount - startFrame);
                                tcs.TrySetResult(new ErrorResponse(
                                    "Editor paused while waiting for frames.",
                                    BuildMetricsPayload(met: false, timedOut: false, observed: observed, elapsedMs: elapsedMs)));
                                return;
                            }

                            int delta = Time.frameCount - startFrame;
                            if (delta >= resolvedFrames)
                            {
                                Cleanup();
                                tcs.TrySetResult(new SuccessResponse(
                                    $"Observed {delta} frame(s) advance in Play mode ({startFrame} -> {Time.frameCount}).",
                                    BuildMetricsPayload(met: true, timedOut: false, observed: delta, elapsedMs: elapsedMs)));
                                return;
                            }
                        }
                    }
                    else
                    {
                        if (EditorApplication.isPlaying)
                        {
                            int delta = Time.frameCount - startFrame;
                            if (delta >= resolvedFrames)
                            {
                                Cleanup();
                                tcs.TrySetResult(new SuccessResponse(
                                    $"Observed {delta} frame(s) advance in Play mode ({startFrame} -> {Time.frameCount}).",
                                    BuildMetricsPayload(met: true, timedOut: false, observed: delta, elapsedMs: elapsedMs)));
                                return;
                            }
                        }
                        else if (editorTicks >= resolvedFrames)
                        {
                            Cleanup();
                            int observed = Math.Max(0, Time.frameCount - startFrame);
                            tcs.TrySetResult(new SuccessResponse(
                                $"Observed {editorTicks} editor tick(s) in Edit mode.",
                                BuildMetricsPayload(met: true, timedOut: false, observed: observed, elapsedMs: elapsedMs)));
                            return;
                        }
                    }

                    if ((DateTime.UtcNow - startUtc).TotalSeconds >= resolvedTimeout)
                    {
                        Cleanup();
                        int observed = armed ? Math.Max(0, Time.frameCount - startFrame) : 0;
                        tcs.TrySetResult(new ErrorResponse(
                            $"Timed out after {resolvedTimeout:0.##}s waiting for {resolvedFrames} frame(s) (observed {observed}, ticks={editorTicks}, isPlaying={EditorApplication.isPlaying}, isFocused={InternalEditorUtility.isApplicationActive}, runInBackground={Application.runInBackground}).",
                            BuildMetricsPayload(met: false, timedOut: true, observed: observed, elapsedMs: elapsedMs)));
                    }
                }
                catch (Exception ex)
                {
                    Cleanup();
                    tcs.TrySetResult(new ErrorResponse($"Error waiting for frames: {ex.Message}"));
                }
            };

            AssemblyReloadEvents.beforeAssemblyReload += onBeforeReload;
            EditorApplication.update += tick;
            if (EditorAutoTickService.IsEnabled)
            {
                try { EditorApplication.QueuePlayerLoopUpdate(); } catch { }
            }

            return tcs.Task;
        }

        // --- Tool Control Methods ---

        private static object SetActiveTool(string toolName)
        {
            try
            {
                Tool targetTool;
                if (Enum.TryParse<Tool>(toolName, true, out targetTool)) // Case-insensitive parse
                {
                    // Check if it's a valid built-in tool
                    if (targetTool != Tool.None && targetTool <= Tool.Custom) // Tool.Custom is the last standard tool
                    {
                        UnityEditor.Tools.current = targetTool;
                        return new SuccessResponse($"Set active tool to '{targetTool}'.");
                    }
                    else
                    {
                        return new ErrorResponse(
                            $"Cannot directly set tool to '{toolName}'. It might be None, Custom, or invalid."
                        );
                    }
                }
                else
                {
                    // Potentially try activating a custom tool by name here if needed
                    // This often requires specific editor scripting knowledge for that tool.
                    return new ErrorResponse(
                        $"Could not parse '{toolName}' as a standard Unity Tool (View, Move, Rotate, Scale, Rect, Transform, Custom)."
                    );
                }
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Error setting active tool: {e.Message}");
            }
        }

        // --- Tag Management Methods ---

        private static object AddTag(string tagName)
        {
            if (string.IsNullOrWhiteSpace(tagName))
                return new ErrorResponse("Tag name cannot be empty or whitespace.");

            // Check if tag already exists
            if (System.Linq.Enumerable.Contains(InternalEditorUtility.tags, tagName))
            {
                return new ErrorResponse($"Tag '{tagName}' already exists.");
            }

            try
            {
                // Add the tag using the internal utility
                InternalEditorUtility.AddTag(tagName);
                // Force save assets to ensure the change persists in the TagManager asset
                AssetDatabase.SaveAssets();
                return new SuccessResponse($"Tag '{tagName}' added successfully.");
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Failed to add tag '{tagName}': {e.Message}");
            }
        }

        private static object RemoveTag(string tagName)
        {
            if (string.IsNullOrWhiteSpace(tagName))
                return new ErrorResponse("Tag name cannot be empty or whitespace.");
            if (tagName.Equals("Untagged", StringComparison.OrdinalIgnoreCase))
                return new ErrorResponse("Cannot remove the built-in 'Untagged' tag.");

            // Check if tag exists before attempting removal
            if (!System.Linq.Enumerable.Contains(InternalEditorUtility.tags, tagName))
            {
                return new ErrorResponse($"Tag '{tagName}' does not exist.");
            }

            try
            {
                // Remove the tag using the internal utility
                InternalEditorUtility.RemoveTag(tagName);
                // Force save assets
                AssetDatabase.SaveAssets();
                return new SuccessResponse($"Tag '{tagName}' removed successfully.");
            }
            catch (Exception e)
            {
                // Catch potential issues if the tag is somehow in use or removal fails
                return new ErrorResponse($"Failed to remove tag '{tagName}': {e.Message}");
            }
        }

        // --- Layer Management Methods ---

        private static object AddLayer(string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                return new ErrorResponse("Layer name cannot be empty or whitespace.");

            // Access the TagManager asset
            SerializedObject tagManager = GetTagManager();
            if (tagManager == null)
                return new ErrorResponse("Could not access TagManager asset.");

            SerializedProperty layersProp = tagManager.FindProperty("layers");
            if (layersProp == null || !layersProp.isArray)
                return new ErrorResponse("Could not find 'layers' property in TagManager.");

            // Check if layer name already exists (case-insensitive check recommended)
            for (int i = 0; i < TotalLayerCount; i++)
            {
                SerializedProperty layerSP = layersProp.GetArrayElementAtIndex(i);
                if (
                    layerSP != null
                    && layerName.Equals(layerSP.stringValue, StringComparison.OrdinalIgnoreCase)
                )
                {
                    return new ErrorResponse($"Layer '{layerName}' already exists at index {i}.");
                }
            }

            // Find the first empty user layer slot (indices 8 to 31)
            int firstEmptyUserLayer = -1;
            for (int i = FirstUserLayerIndex; i < TotalLayerCount; i++)
            {
                SerializedProperty layerSP = layersProp.GetArrayElementAtIndex(i);
                if (layerSP != null && string.IsNullOrEmpty(layerSP.stringValue))
                {
                    firstEmptyUserLayer = i;
                    break;
                }
            }

            if (firstEmptyUserLayer == -1)
            {
                return new ErrorResponse("No empty User Layer slots available (8-31 are full).");
            }

            // Assign the name to the found slot
            try
            {
                SerializedProperty targetLayerSP = layersProp.GetArrayElementAtIndex(
                    firstEmptyUserLayer
                );
                targetLayerSP.stringValue = layerName;
                // Apply the changes to the TagManager asset
                tagManager.ApplyModifiedProperties();
                // Save assets to make sure it's written to disk
                AssetDatabase.SaveAssets();
                return new SuccessResponse(
                    $"Layer '{layerName}' added successfully to slot {firstEmptyUserLayer}."
                );
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Failed to add layer '{layerName}': {e.Message}");
            }
        }

        private static object RemoveLayer(string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                return new ErrorResponse("Layer name cannot be empty or whitespace.");

            // Access the TagManager asset
            SerializedObject tagManager = GetTagManager();
            if (tagManager == null)
                return new ErrorResponse("Could not access TagManager asset.");

            SerializedProperty layersProp = tagManager.FindProperty("layers");
            if (layersProp == null || !layersProp.isArray)
                return new ErrorResponse("Could not find 'layers' property in TagManager.");

            // Find the layer by name (must be user layer)
            int layerIndexToRemove = -1;
            for (int i = FirstUserLayerIndex; i < TotalLayerCount; i++) // Start from user layers
            {
                SerializedProperty layerSP = layersProp.GetArrayElementAtIndex(i);
                // Case-insensitive comparison is safer
                if (
                    layerSP != null
                    && layerName.Equals(layerSP.stringValue, StringComparison.OrdinalIgnoreCase)
                )
                {
                    layerIndexToRemove = i;
                    break;
                }
            }

            if (layerIndexToRemove == -1)
            {
                return new ErrorResponse($"User layer '{layerName}' not found.");
            }

            // Clear the name for that index
            try
            {
                SerializedProperty targetLayerSP = layersProp.GetArrayElementAtIndex(
                    layerIndexToRemove
                );
                targetLayerSP.stringValue = string.Empty; // Set to empty string to remove
                // Apply the changes
                tagManager.ApplyModifiedProperties();
                // Save assets
                AssetDatabase.SaveAssets();
                return new SuccessResponse(
                    $"Layer '{layerName}' (slot {layerIndexToRemove}) removed successfully."
                );
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Failed to remove layer '{layerName}': {e.Message}");
            }
        }

        // --- Package Deployment Methods ---

        private static object DeployPackage()
        {
            try
            {
                var result = MCPServiceLocator.Deployment.DeployFromStoredSource();
                if (!result.Success)
                    return new ErrorResponse(result.Message);

                return new SuccessResponse(result.Message, new
                {
                    source_path = result.SourcePath,
                    target_path = result.TargetPath,
                    backup_path = result.BackupPath
                });
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Deploy failed: {e.Message}");
            }
        }

        private static object RestorePackage()
        {
            try
            {
                var result = MCPServiceLocator.Deployment.RestoreLastBackup();
                if (!result.Success)
                    return new ErrorResponse(result.Message);

                return new SuccessResponse(result.Message, new
                {
                    target_path = result.TargetPath,
                    backup_path = result.BackupPath
                });
            }
            catch (Exception e)
            {
                return new ErrorResponse($"Restore failed: {e.Message}");
            }
        }

        // --- Helper Methods ---

        /// <summary>
        /// Gets the SerializedObject for the TagManager asset.
        /// </summary>
        private static SerializedObject GetTagManager()
        {
            try
            {
                // Load the TagManager asset from the ProjectSettings folder
                UnityEngine.Object[] tagManagerAssets = AssetDatabase.LoadAllAssetsAtPath(
                    "ProjectSettings/TagManager.asset"
                );
                if (tagManagerAssets == null || tagManagerAssets.Length == 0)
                {
                    McpLog.Error("[ManageEditor] TagManager.asset not found in ProjectSettings.");
                    return null;
                }
                // The first object in the asset file should be the TagManager
                return new SerializedObject(tagManagerAssets[0]);
            }
            catch (Exception e)
            {
                McpLog.Error($"[ManageEditor] Error accessing TagManager.asset: {e.Message}");
                return null;
            }
        }

        // --- Example Implementations for Settings ---
        /*
        private static object SetGameViewResolution(int width, int height) { ... }
        private static object SetQualityLevel(JToken qualityLevelToken) { ... }
        */
    }
}
