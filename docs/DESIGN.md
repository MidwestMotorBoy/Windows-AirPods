# AirBridge design: iPhone/Mac-style AirPods switching on Windows

Goal: AirPods Pro 3 should follow you to the PC the way they follow you between an iPhone and a Mac,
without stealing them for a Windows ding and without turning off Secure Boot.

## 1. What Windows lets us do with Secure Boot on

Apple's devices coordinate over a private protocol (AAP) that runs on a raw Bluetooth L2CAP channel.
Windows only gives normal apps RFCOMM and BLE. Opening an L2CAP channel needs a kernel driver, and the one
existing driver (MagicPods' MagicAAP) is unsigned and requires Windows Test Mode, which means Secure Boot
off. So AAP is out. Here's what's left, all from a normal user-mode app:

| Need | How | Secure Boot OK? |
|---|---|---|
| In-ear / in-case / battery | AirPods broadcast an unencrypted BLE "proximity pairing" status packet. We listen passively. | Yes |
| Connect / disconnect audio | Microsoft's Bluetooth audio driver exposes `KSPROPSETID_BtAudio` ONESHOT_RECONNECT / DISCONNECT (what the Settings "Connect" button does). Reached via IKsControl. | Yes |
| Is the PC playing media? | Windows media controls (GSMTC) for "Playing", WASAPI session meters for loudness and which app. | Yes |
| Is it a system ding? | WASAPI marks the System Sounds session. | Yes |
| Is it a call? | An app capturing the microphone. | Yes |
| Am I at the PC? | Last keyboard/mouse input, lock state. | Yes |
| Make AirPods the default output | IPolicyConfig (undocumented, used by every audio switcher). | Yes |
| Toggle ANC from the PC | Needs AAP. | **No** |
| Stop the iPhone from grabbing them back | Needs Apple's iCloud handoff. | **No** |

## 2. Gestures

Good news: these mostly live in the AirPods' firmware, not the computer.

* **Press and hold → noise control.** The stem cycles ANC / Transparency / Adaptive on its own, on any device.
  Which modes it cycles is stored in the AirPods. Set it once on the iPhone (Settings → your AirPods →
  Press and Hold) and it carries over to the PC.
* **Swipe up/down → volume.** The AirPods send standard Bluetooth AVRCP volume commands. Windows supports
  AVRCP absolute volume, so this should work natively. **To verify on your PC** (it's on the test list below).
* **Press → play/pause, double → next.** Standard AVRCP, works on Windows today.
* **Not possible without AAP:** changing ANC from a PC menu, conversation awareness, head gestures,
  re-mapping what the stem does.

## 3. The switching rules

Implemented in `src/AirBridge.Core/SwitchEngine.cs`, all thresholds in `SwitchSettings.cs`, every rule has a
test in `tests/AirBridge.Core.Tests/Scenarios.cs`.

### What counts as the PC "wanting" the AirPods (`AudioDemandClassifier`)

* **Never:** the Windows System Sounds session (dings, alerts, volume blips), however long.
* **Never:** any app sound shorter than 4 s (Discord/Slack/Teams message pings, a browser notification).
* **Media:** an app reports **Playing** to the Windows media controls for 1 s (YouTube, Spotify, Netflix…),
  or an app without media controls (a game) stays audible for 4 s.
* **Call:** any app capturing the microphone (Teams, Zoom, Discord voice).

### When the PC takes them (all must be true)

1. The AirPods' own sensors say they're **in your ears** (seen within 45 s). If we can't see them, we don't take them.
2. You're **at the PC**: keyboard/mouse in the last 90 s (5 min for calls), and the PC isn't locked.
3. One of:
   * the PC has **Media** or **Call** demand, or
   * **you just put them in** (they'd been out ≥ 20 s, not just re-seated) while using the PC, *and* the PC is
     playing or had something playing/paused in the last 5 min.

### Anti ping-pong (the phone movie case)

If the AirPods leave the PC and we didn't do it (you tapped them over on the iPhone), the PC backs off:
for 15 min, audio that was already going on the PC can't take them back. Only something you **start**
after the handoff (hit play again, start a call) can. Putting them in fresh at the PC also counts.

### The iPhone gets them back hands-free

The iPhone won't take AirPods away from a non-Apple device by itself, so the PC watches for it instead.
Every iPhone broadcasts an unencrypted "Nearby Info" BLE message whose action code says what it's doing
(0x05 audio playing with the screen locked, 0x09 video playing, 0x0E call; per the
[furiousMAC research](https://github.com/furiousMAC/continuity/blob/master/messages/nearby_info.md)).
Rule: **whoever started playing last gets the AirPods.**

* iPhone starts playing after the PC's audio started → PC pauses, disconnects, and won't grab them back for
  that same audio. The AirPods return to the iPhone.
* PC audio that started before the phone's can't take them. Pressing play on the PC afterwards can.
* Putting the AirPods in while the phone plays leaves them on the phone.

Limits: the codes come from research on older iOS and are logged for calibration. Audio playing with the
phone's screen *on* may not have its own code. Any nearby Apple device (a Mac, a roommate's phone) can trigger it,
so only strong signals count (−60 dBm by default).

### When the PC lets go

Letting go matters as much as taking: a non-Apple device holding the AirPods is what makes the iPhone
fail to grab them. The PC disconnects when:

* both buds are back **in the case** for 5 s,
* both buds have been **out of your ears** for 60 s,
* the PC has been **locked** for 2 min with nothing playing,
* **nothing has played on the PC for 60 s**, even if you're still using it. The iPhone won't pull AirPods away
  from a non-Apple device by itself, so the PC must let go for the phone to get them back hands-free,
* the AirPods **reconnected to the PC on their own** (they go back to the last device they used, which is now
  the PC) and nothing on the PC needs them within 5 s,
* you choose **Give back to phone** in the tray.

It never drops a call.

### Ear detection

While connected: take a bud out → PC media pauses. Put it back within 3 min → only what we paused resumes.

### No loud surprises

When Bluetooth headphones drop, Windows switches to the speakers and keeps playing. AirBridge stops that:

* **Speakers are muted while the AirPods are the PC's output.** You can't hear the difference because nothing
  plays there anyway. When the AirPods leave, for any reason (we release them, the phone takes them, the battery
  dies), Windows falls back to an output that's *already* muted. There's no gap to race.
* **Media pauses** on any disconnect, and *before* we disconnect on purpose, so the music stops in your ears.
* A notification says so. Click it or press any volume key to unmute (Windows unmutes on volume keys).
  The tray menu also has **Unmute speakers**. Outputs you had muted yourself are left alone, and
  everything we muted is unmuted when AirBridge exits.
* Put them back on within 3 minutes and what we paused resumes, like on an iPhone.

### Manual controls (tray icon)

Connect now · Give back to phone · Pause auto-switching for 1 hour · battery/status line.

## 3b. What else Apple does, and where we stand

| Apple behavior | AirBridge |
|---|---|
| Pause when a bud comes out, resume when it goes back | Done |
| Pause when headphones disconnect (never fall back to speakers loudly) | Done: pause + pre-muted speakers |
| "AirPods moved to Mac" banner with a way to move them back | Done: notification, click to give back |
| Battery card when you open the case nearby | Done: notification on lid open |
| Low battery warning | Done: once at 10% |
| Each device remembers its own volume | Windows already keeps a volume per output |
| Music stays high quality when the mic is idle | Done: PC's own mic stays default, so an app opening the mic doesn't drop the AirPods to call quality |
| Calls ring in the AirPods wherever you are | Calls on the PC claim the AirPods; phone calls are the phone's business |
| Only connect automatically if you used this device last ("When last connected") | Partly: the yield rule. Could add a strict mode later |
| Conversation awareness, ANC menu, spatial audio, head gestures | Not possible without AAP (needs a kernel driver) |
| Find My, firmware updates | Phone only |

## 4. Edge cases and how they're handled

| Situation | Result |
|---|---|
| Watching a movie on the phone, Windows dings | Ignored (System Sounds). |
| Slack/Discord ping while on the phone | Ignored (< 4 s). |
| Autoplaying tab while you're on the couch | Ignored (no PC input in 90 s). |
| Phone movie, AirPods in, you sit down and start a YouTube video | PC takes them. |
| You tap them back to the phone, PC video still playing | PC backs off until you start something new. |
| Re-seating a bud during a phone movie at the desk | Not a "put on" (needs ≥ 20 s out). |
| Put AirPods on at the desk, PC silent, phone playing a podcast | PC leaves them (no PC audio). Setting `ClaimOnPutOnWithoutAudio` flips this. |
| PC locked, music playing | Never claims while locked; releases after 2 min locked if nothing is playing. |
| Teams call starts while AirPods are on the phone, you're at the PC | PC takes them immediately (calls skip the 4 s wait). |
| AirPods in the case | Never claims; releases within 5 s. |
| Can't see BLE status (Bluetooth adapter can't scan, far away) | Doesn't auto-claim; manual Connect still works. |
| A roommate's AirPods Pro 3 nearby | Risk: their status could be read as yours. Mitigated by a −70 dBm signal floor. See open questions. |
| iPhone takes them mid-YouTube on the PC | Video pauses, speakers were already muted, notification offers unmute. |
| You muted the speakers yourself | Left alone; we only unmute what we muted. |
| AirBridge quits or crashes while AirPods connected | Normal exit unmutes. A crash leaves speakers muted; a volume key fixes it. |
| Two connect attempts in a row fail | Retries at most every 15 s. |

## 5. Ideas that push back on the original ask

* **"Put them in → audio moves over" only when the PC has audio.** Taking them on every put-on would steal
  them from a phone movie the moment you sit at your desk. With a recent-media check it does what you
  described ("I'm doing something on my PC and put them in") without that risk.
* **Letting go is half the feature.** Apple's switching feels seamless partly because the Mac releases
  quickly. The release rules above are as important as the claim rules.
* **Don't build ANC control into v1.** It needs AAP and a kernel driver. The stem press-and-hold already
  does it in firmware. If Microsoft ever exposes L2CAP to apps, or a properly signed AAP driver appears,
  we add a "Noise control" menu then.
* **A phone-side helper isn't possible**, so the iPhone can't be told "the PC has them". The phone may still
  grab them when it starts audio; the yield rule keeps us from fighting back.

## 6. Must verify on your PC (first test session)

These are things no documentation answers and the code assumes:

1. **Does the PC connecting kick the iPhone off, or do both stay connected?** Log `Connect sent`, then check the phone.
2. **When the iPhone takes them back, does Windows see a disconnect?** If the AirPods stay connected to both and
   just route audio to the phone, the yield rule never fires. We'd then need to detect "connected but silent".
3. **Do AirPods Pro 3 keep advertising in-ear status while connected to the PC?** Turn on `LogRawAdvertisements`.
4. **Is the Pro 3 status byte the same as Pro 2?** Same log: compare in-ear bits while taking buds out.
5. **Swipe volume** changes Windows volume.
6. **KS reconnect works** on your Bluetooth adapter (Intel/Realtek/etc.) with the AirPods disconnected but paired.

## 7. Layout

```
src/AirBridge.Core     Rules engine, audio demand classifier, BLE packet parser (no Windows deps, unit tested)
src/AirBridge.App      Windows tray app: BLE scanner, WASAPI + media monitors, Bluetooth connect, IPolicyConfig
tests/AirBridge.Core.Tests
```

## Sources

* AirPods BLE packet layout and model ids (Pro 3 = 0x2027): [AirPodsDesktop AppleCP.h](https://github.com/SpriteOvO/AirPodsDesktop/blob/main/Source/Core/AppleCP.h)
* AAP needs L2CAP; Linux/Android implementation: [LibrePods](https://github.com/librepods-org/librepods)
* MagicAAP driver requires Test Mode: [magicpods.app/magicaap](https://magicpods.app/magicaap/)
* L2CAP only from kernel profile drivers: [Microsoft Bluetooth driver stack](https://learn.microsoft.com/windows-hardware/drivers/bluetooth/bluetooth-driver-stack)
* Connect/disconnect property: [KSPROPSETID_BtAudio](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/kspropsetid-btaudio)
