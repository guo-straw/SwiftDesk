---
name: swiftdesk
description: Use SwiftDesk MCP to operate a user-selected Windows application or shared browser tab on Windows.
---

# SwiftDesk

Use the main session by default. Only start or use a Windows child session when explicitly requested for this task. Never change sessions or open an independent browser as a fallback.

The main session shows progress automatically. Use the tool result for completion and recovery decisions. The pet never needs to be clicked.

1. Check `status` for the server version, authorized tabs and browser notices. Use only the user's target. If the intended target is ambiguous, stop and ask which one.
2. For a desktop window, pass a distinctive title fragment to `windows` with `inspect=true`. Use its window ID and exact title with `run`. Use `inspect` with `since` set to the previous revision to request changes. Apply `changed` by index and trim to `count` when `delta=true`. Otherwise replace the previous controls.
3. Default to real foreground input with `run` and the exact window ID and title, including for visible browsers. Leave `activate` off unless switching is requested. For an existing shared tab, confirm the exact origin and use the page ID from `status`. Verify the visible page before acting. Use shared web steps for observation. Only use DOM writes when expressly requested. Recheck the tab after navigation. A paused extension requires the user to resume sharing.
4. For a known target, use `flow` with one exact `expectedTitle` for real input. An `origin` selects DOM mode. Group authorized actions into at most 24 steps per call. End with a wait for the known success state or a read of the result. Request full controls only when needed.
5. Keep the user's approval settings. Never enter or collect passwords, verification codes, access tokens or cookies. Do not use another channel to bypass an approval refusal. Stop on user takeover and wait for a new request. Never retry by switching input modes. After an error, check completed and pending steps and inspect actual state before deciding what remains.
6. Use `metrics` for local process statistics. Only use `web.open` to open a temporary browser when requested. `web.close` applies to that independent browser only.

If a child session is explicitly requested, run `Start-Child.ps1 -UseChild` from the installation directory. Ask the user to authenticate locally when prompted. Verify `status.child.ready` and pass `desktop=child` on each windows, inspect and run request. Browser tools and flow remain on the main session.
