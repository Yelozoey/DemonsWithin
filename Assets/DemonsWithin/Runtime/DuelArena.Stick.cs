using UnityEngine;
using UnityEngine.InputSystem;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace DemonsWithin
{
    // Bottom-left, safe-area coordinates. Only a new contact can take ownership.
    // A finger operating the camera/buttons cannot turn into a movement finger.
    internal sealed class DuelTouchStick
    {
        private int owner;
        internal bool Held => owner != 0;
        internal Vector2 Origin { get; private set; }
        internal Vector2 Raw { get; private set; }
        internal float Radius { get; private set; }
        private Rect area;

        internal void Cancel()
        {
            owner = 0;
            Raw = Vector2.zero;
        }

        internal bool Sample(int id, TouchPhase phase, Vector2 point, Rect safe)
        {
            if (Held && safe != area) Cancel();
            if (id <= 0 || safe.width <= 0f || safe.height <= 0f) return false;
            if (!Held)
            {
                if (phase != TouchPhase.Began || !safe.Contains(point) ||
                    point.x > safe.xMin + safe.width * .43f || point.y > safe.yMin + safe.height * .56f)
                    return false;
                area = safe;
                owner = id;
                Radius = .124f * Mathf.Min(area.width, area.height);
                Origin = point;
            }
            if (id != owner) return false;
            if (phase is TouchPhase.Canceled or TouchPhase.Ended or TouchPhase.None)
                Cancel();
            else Raw = Vector2.ClampMagnitude((point - Origin) / Radius, 1f);
            return true;
        }

        internal void Poll(Touchscreen screen, Rect safe)
        {
            if (screen != null && safe.width > 0f && safe.height > 0f)
            {
                // The owner can leave on the very frame a new finger arrives.
                // Resolve the old contact first, independent of device slot order.
                if (Held && safe == area)
                {
                    foreach (var contact in screen.touches)
                    {
                        if (contact.touchId.ReadValue() != owner) continue;
                        Sample(owner, contact.phase.ReadValue(), contact.position.ReadValue(), safe);
                        if (Held) return;
                        break;
                    }
                }
                Cancel();
                foreach (var contact in screen.touches)
                    if (contact.phase.ReadValue() == TouchPhase.Began &&
                        Sample(contact.touchId.ReadValue(), TouchPhase.Began, contact.position.ReadValue(), safe))
                        return;
            }
            else Cancel();
        }

        internal void Draw()
        {
            if (!Held || Event.current.type != EventType.Repaint) return;
            // Keep the indicator inside the safe area even for a press by a notch.
            Vector2 center = new(Mathf.Clamp(Origin.x, area.xMin + Radius, area.xMax - Radius),
                Screen.height - Mathf.Clamp(Origin.y, area.yMin + Radius, area.yMax - Radius));
            Disc(center, Radius, new Color(.06f, .05f, .10f, .34f));
            Disc(center, Radius, new Color(.99f, .78f, .50f, .67f), Mathf.Max(1f, Radius * .026f));
            Disc(center + new Vector2(Raw.x, -Raw.y) * (.71f * Radius), .275f * Radius,
                new Color(1f, .86f, .65f, .84f));

            static void Disc(Vector2 p, float radius, Color tint, float edge = 0f) =>
                GUI.DrawTexture(new Rect(p.x - radius, p.y - radius, radius * 2f, radius * 2f),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 1f, tint, edge, radius);
        }
    }

    public sealed partial class DuelArena
    {
        private readonly DuelTouchStick touchStick = new();
        private DuelStick analogStick;
        private bool usingAnalog, lostFocus, appPaused;
        private Gamepad lastPad;

        private void OnApplicationFocus(bool focus)
        {
            lostFocus = !focus;
            if (!focus) ClearStick(recordRelease: true);
        }

        private void OnApplicationPause(bool suspended)
        {
            appPaused = suspended;
            if (suspended) ClearStick(recordRelease: true);
        }

        private void ClearStick(bool recordRelease = false)
        {
            // A paused or background arena won't receive the contact's Ended
            // event. Record its release at the last completed combat step.
            if (recordRelease && input != null && filmPath == null && !paused && !lucyDemo &&
                player != null && demon != null && !Finished && !IsSpectating)
            {
                if (movement != Vector2.zero) recording.RecordInput(combatStep, "Move", "Canceled");
                if (sprintHeld) recording.RecordInput(combatStep, "Sprint", "Canceled");
                if (walkHeld) recording.RecordInput(combatStep, "Walk", "Canceled");
                if (guard) recording.RecordInput(combatStep, "Guard", "Canceled");
            }
            guard = false;
            touchStick.Cancel();
            analogStick = default;
            lastPad = null;
            usingAnalog = false;
            movement = Vector2.zero;
            sprintHeld = walkHeld = false;
        }

        private void ReadStick()
        {
            Vector2 previous = movement;
            bool previousWalk = walkHeld, previousSprint = sprintHeld, wasAnalog = usingAnalog;
            if (lostFocus || appPaused)
            {
                ClearStick();
                return;
            }
            var keyboard = input["Move"].ReadValue<Vector2>();
            bool sprint = (input.FindAction("Sprint") ?? input.FindAction("Run"))?.IsPressed() == true;
            bool walk = input.FindAction("Walk")?.IsPressed() == true;
            if (cameraSettingsOpen || Finished)
                touchStick.Cancel();
            else
                touchStick.Poll(Touchscreen.current, Screen.safeArea);

            // Read the unprocessed axis, otherwise the Input System's built-in
            // dead zone would be applied a second time by the shared filter.
            var pad = !cameraSettingsOpen && !Finished &&
                !touchStick.Held && keyboard.sqrMagnitude <= .01f ? Gamepad.current : null;
            bool changed = pad != lastPad;
            lastPad = pad;
            Vector2 raw = touchStick.Held ? touchStick.Raw :
                pad != null ? pad.leftStick.ReadUnprocessedValue() : Vector2.zero;
            analogStick = DuelStick.Analog(raw, changed ? default : analogStick, player);
            usingAnalog = touchStick.Held || analogStick.Moving;
            DuelStick stick = usingAnalog ? analogStick : new DuelStick(keyboard,
                sprint ? DuelGait.Sprint : walk ? DuelGait.Walk : DuelGait.Run);
            movement = stick.Axis;
            sprintHeld = usingAnalog ? stick.Moving && stick.Gait == DuelGait.Sprint : sprint;
            walkHeld = usingAnalog ? stick.Moving && stick.Gait == DuelGait.Walk : walk;
            if ((!wasAnalog && !usingAnalog) || pauseInputFrame == Time.frameCount ||
                Finished || IsSpectating || lucyDemo) return;
            // The keyboard is recorded via actionTriggered. Analog devices do
            // not produce those events, so record the actual post-filter axis.
            if (movement != previous)
                recording.RecordInput(combatStep, "Move", stick.Moving ? "Performed" : "Canceled", movement);
            if (previousSprint != sprintHeld)
                recording.RecordInput(combatStep, "Sprint", sprintHeld ? "Performed" : "Canceled");
            if (previousWalk != walkHeld)
                recording.RecordInput(combatStep, "Walk", walkHeld ? "Performed" : "Canceled");
        }
    }
}
