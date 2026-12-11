using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;

namespace Content.Android;

/// <summary>
///     Runtime half of the touch fix that <see cref="EnginePatcher"/> injects into engine builds
///     downloaded by the launcher.
/// </summary>
/// <remarks>
///     The injected IL is only <c>call EngineTouchBridge.Handle(this, args)</c>, everything else is
///     done here with reflection. That keeps the patch working across engine versions: the members
///     we need (<c>MobileOverlay</c>, <c>HandleTouch</c>, the event args properties,
///     <c>IInputManager</c> key events) exist in the mobile port's engine builds, while the way to
///     move the mouse differs between versions, so it is probed once and cached.
/// </remarks>
public static class EngineTouchBridge
{
    private static readonly object Sync = new();
    private static EngineApi? _api;
    private static bool _disabled;

    /// <summary>
    ///     Entry point called from the patched <c>UserInterfaceManager.TouchFinger</c>.
    /// </summary>
    public static void Handle(object uiManager, object finger)
    {
        if (_disabled)
            return;

        try
        {
            var api = _api;
            if (api == null)
            {
                lock (Sync)
                {
                    if (_api == null)
                    {
                        var uiType = uiManager.GetType();
                        var clydeType = uiType
                            .GetField("_clyde", BindingFlags.Instance | BindingFlags.NonPublic)?
                            .GetValue(uiManager)?.GetType();

                        _api = EngineApi.TryCreate(uiType, finger.GetType(), clydeType);
                        if (_api != null)
                            Log($"touch bridge active ({uiType.Assembly.GetName().Name} {uiType.Assembly.GetName().Version})");
                    }

                    api = _api;
                    if (api == null)
                    {
                        _disabled = true;
                        Log("touch bridge disabled: engine API not recognised");
                        return;
                    }
                }
            }

            api.Handle(uiManager, finger);
        }
        catch (Exception e)
        {
            // Never let a touch take the game down; fall back to stock behaviour.
            _disabled = true;
            Log($"touch bridge disabled after error: {e.Message}");
        }
    }

    private static void Log(string message)
    {
        Console.WriteLine($"[EngineTouch] {message}");
    }

    private sealed class EngineApi
    {
        private readonly PropertyInfo _mobileOverlay;
        private readonly PropertyInfo _visibleInTree;
        private readonly MethodInfo _handleTouch;

        private readonly PropertyInfo _action;
        private readonly PropertyInfo _fingerId;
        private readonly PropertyInfo _coordinates;
        private readonly PropertyInfo? _coordinatesPosition;

        private readonly FieldInfo _clydeField;
        private readonly FieldInfo _inputField;
        private readonly FieldInfo? _hoveredWindowField;
        private readonly FieldInfo? _lastMousePosField;

        private readonly MethodInfo? _setSyntheticMousePosition;
        private readonly MethodInfo? _sendMouseMove;
        private readonly MethodInfo? _uiMouseMove;
        private readonly ConstructorInfo? _mouseMoveArgsCtor;

        private readonly MethodInfo _keyDown;
        private readonly MethodInfo _keyUp;
        private readonly ConstructorInfo _keyArgsCtor;
        private readonly object _mouseLeftKey;

        // Per-session touch state.
        private long? _activeFinger;
        private bool _buttonDown;

        private EngineApi(
            PropertyInfo mobileOverlay,
            PropertyInfo visibleInTree,
            MethodInfo handleTouch,
            PropertyInfo action,
            PropertyInfo fingerId,
            PropertyInfo coordinates,
            PropertyInfo? coordinatesPosition,
            FieldInfo clydeField,
            FieldInfo inputField,
            FieldInfo? hoveredWindowField,
            FieldInfo? lastMousePosField,
            MethodInfo? setSyntheticMousePosition,
            MethodInfo? sendMouseMove,
            MethodInfo? uiMouseMove,
            ConstructorInfo? mouseMoveArgsCtor,
            MethodInfo keyDown,
            MethodInfo keyUp,
            ConstructorInfo keyArgsCtor,
            object mouseLeftKey)
        {
            _mobileOverlay = mobileOverlay;
            _visibleInTree = visibleInTree;
            _handleTouch = handleTouch;
            _action = action;
            _fingerId = fingerId;
            _coordinates = coordinates;
            _coordinatesPosition = coordinatesPosition;
            _clydeField = clydeField;
            _inputField = inputField;
            _hoveredWindowField = hoveredWindowField;
            _lastMousePosField = lastMousePosField;
            _setSyntheticMousePosition = setSyntheticMousePosition;
            _sendMouseMove = sendMouseMove;
            _uiMouseMove = uiMouseMove;
            _mouseMoveArgsCtor = mouseMoveArgsCtor;
            _keyDown = keyDown;
            _keyUp = keyUp;
            _keyArgsCtor = keyArgsCtor;
            _mouseLeftKey = mouseLeftKey;
        }

        public static EngineApi? TryCreate(Type uiManagerType, Type eventArgsType, Type? clydeRuntimeType)
        {
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            var engine = uiManagerType.Assembly;

            var mobileOverlay = uiManagerType.GetProperty("MobileOverlay", instance);
            var overlayType = mobileOverlay?.PropertyType;
            var visibleInTree = overlayType?.GetProperty("VisibleInTree", instance);
            var handleTouch = overlayType?.GetMethod("HandleTouch", instance, null, new[] { eventArgsType }, null);

            if (mobileOverlay == null || visibleInTree == null || handleTouch == null || handleTouch.ReturnType != typeof(bool))
                return null;

            var action = eventArgsType.GetProperty("Action", instance);
            var fingerId = eventArgsType.GetProperty("FingerId", instance);
            var coordinates = eventArgsType.GetProperty("Coordinates", instance);
            if (action == null || fingerId == null || coordinates == null)
                return null;

            var coordinatesPosition = coordinates.PropertyType.GetProperty("Position", instance);

            var clydeField = uiManagerType.GetField("_clyde", instance);
            var inputField = uiManagerType.GetField("_inputManager", instance);
            if (clydeField == null || inputField == null)
                return null;

            // The engine exposes IClydeInternal, but the members we need live on the implementation,
            // so probe the concrete type too (it is only known once an instance exists).
            var clydeTypes = new List<Type> { clydeField.FieldType };
            if (clydeRuntimeType != null && clydeRuntimeType != clydeField.FieldType)
                clydeTypes.Insert(0, clydeRuntimeType);

            MethodInfo? syntheticMove = null;
            MethodInfo? sendMouseMove = null;
            FieldInfo? hoveredWindowField = null;
            FieldInfo? lastMousePosField = null;

            foreach (var candidate in clydeTypes)
            {
                syntheticMove ??= candidate.GetMethod("SetSyntheticMousePosition", instance, null, new[] { coordinates.PropertyType }, null);
                sendMouseMove ??= candidate.GetMethod("SendMouseMove", instance);
                hoveredWindowField ??= candidate.GetField("_currentHoveredWindow", instance);
                lastMousePosField ??= hoveredWindowField?.FieldType.GetField("LastMousePos", instance);
            }

            ConstructorInfo? mouseMoveArgsCtor = null;
            MethodInfo? uiMouseMove = null;
            var mouseMoveArgs = engine.GetType("Robust.Client.Input.MouseMoveEventArgs");
            if (mouseMoveArgs != null)
            {
                foreach (var ctor in mouseMoveArgs.GetConstructors(instance))
                {
                    var parameters = ctor.GetParameters();
                    if (parameters.Length == 2 &&
                        parameters[0].ParameterType == typeof(Vector2) &&
                        parameters[1].ParameterType == coordinates.PropertyType)
                    {
                        mouseMoveArgsCtor = ctor;
                        break;
                    }
                }

                uiMouseMove = uiManagerType.GetMethod("MouseMove", instance, null, new[] { mouseMoveArgs }, null);
            }

            var keyEventArgs = engine.GetType("Robust.Client.Input.KeyEventArgs");
            var keyboardKey = engine.GetType("Robust.Client.Input.Keyboard+Key");
            if (keyEventArgs == null || keyboardKey == null)
                return null;

            var mouseLeftField = keyboardKey.GetField("MouseLeft", BindingFlags.Public | BindingFlags.Static);
            if (mouseLeftField == null)
                return null;

            ConstructorInfo? keyArgsCtor = null;
            foreach (var ctor in keyEventArgs.GetConstructors(instance))
            {
                var parameters = ctor.GetParameters();
                // (Key, repeat, alt, control, shift, system, scanCode[, rawCode, altGr])
                if (parameters.Length >= 7 &&
                    parameters[0].ParameterType == keyboardKey &&
                    parameters[1].ParameterType == typeof(bool) &&
                    parameters[6].ParameterType == typeof(int))
                {
                    keyArgsCtor = ctor;
                    break;
                }
            }

            if (keyArgsCtor == null)
                return null;

            var inputManagerInterface = engine.GetType("Robust.Client.Input.IInputManager");
            var keyDown = inputManagerInterface?.GetMethod("KeyDown") ?? inputField.FieldType.GetMethod("KeyDown", instance);
            var keyUp = inputManagerInterface?.GetMethod("KeyUp") ?? inputField.FieldType.GetMethod("KeyUp", instance);
            if (keyDown == null || keyUp == null)
                return null;

            return new EngineApi(
                mobileOverlay,
                visibleInTree,
                handleTouch,
                action,
                fingerId,
                coordinates,
                coordinatesPosition,
                clydeField,
                inputField,
                hoveredWindowField,
                lastMousePosField,
                syntheticMove,
                sendMouseMove,
                uiMouseMove,
                mouseMoveArgsCtor,
                keyDown,
                keyUp,
                keyArgsCtor,
                mouseLeftField.GetValue(null)!);
        }

        public void Handle(object uiManager, object finger)
        {
            var overlay = _mobileOverlay.GetValue(uiManager);
            if (overlay != null && (bool)_visibleInTree.GetValue(overlay)!)
            {
                // Touches the on-screen HUD claims keep behaving exactly like before.
                if ((bool)_handleTouch.Invoke(overlay, new[] { finger })!)
                    return;
            }

            var action = _action.GetValue(finger)?.ToString();
            var fingerId = Convert.ToInt64(_fingerId.GetValue(finger));
            var coordinates = _coordinates.GetValue(finger)!;

            switch (action)
            {
                case "Down":
                    if (_activeFinger != null)
                        return;

                    _activeFinger = fingerId;
                    MoveTo(uiManager, coordinates);
                    Button(uiManager, true);
                    break;

                case "Motion":
                    if (_activeFinger != fingerId)
                        return;

                    MoveTo(uiManager, coordinates);
                    break;

                case "Up":
                case "Cancel":
                case "Canceled":
                    if (_activeFinger != fingerId)
                        return;

                    MoveTo(uiManager, coordinates);
                    Button(uiManager, false);
                    _activeFinger = null;
                    break;
            }
        }

        private void MoveTo(object uiManager, object coordinates)
        {
            var clyde = _clydeField.GetValue(uiManager);
            if (clyde == null)
                return;

            // Older engines keep the pointer position in the hovered window; setting it directly
            // makes a click land where the finger is without waiting for an event to be pumped.
            if (_hoveredWindowField != null && _lastMousePosField != null && _coordinatesPosition != null)
            {
                var window = _hoveredWindowField.GetValue(clyde);
                if (window != null && _coordinatesPosition.GetValue(coordinates) is Vector2 position)
                    _lastMousePosField.SetValue(window, position);
            }

            if (_setSyntheticMousePosition != null)
            {
                _setSyntheticMousePosition.Invoke(clyde, new[] { coordinates });
            }
            else if (_sendMouseMove != null && _mouseMoveArgsCtor != null)
            {
                // Feed the regular mouse-move event so the UI highlight follows the finger too.
                var args = _mouseMoveArgsCtor.Invoke(new[] { (object) Vector2.Zero, coordinates });
                _sendMouseMove.Invoke(clyde, new[] { args });
            }
            else if (_uiMouseMove != null && _mouseMoveArgsCtor != null)
            {
                var args = _mouseMoveArgsCtor.Invoke(new[] { (object) Vector2.Zero, coordinates });
                _uiMouseMove.Invoke(uiManager, new[] { args });
            }
        }

        private void Button(object uiManager, bool down)
        {
            if (_buttonDown == down)
                return;

            var input = _inputField.GetValue(uiManager);
            if (input == null)
                return;

            // KeyEventArgs(key, repeat, alt, control, shift, system, scanCode[, ...]) - repeat stays false
            // and any newer trailing parameters get their default value.
            var parameters = _keyArgsCtor.GetParameters();
            var keyArgs = new object?[parameters.Length];
            keyArgs[0] = _mouseLeftKey;
            for (var i = 1; i < 6 && i < keyArgs.Length; i++)
                keyArgs[i] = false;
            if (keyArgs.Length > 6)
                keyArgs[6] = 0;
            for (var i = 7; i < keyArgs.Length; i++)
            {
                var type = parameters[i].ParameterType;
                keyArgs[i] = type.IsValueType ? Activator.CreateInstance(type) : null;
            }

            var args = _keyArgsCtor.Invoke(keyArgs);
            var method = down ? _keyDown : _keyUp;
            method.Invoke(input, new[] { args });
            _buttonDown = down;
        }
    }
}
