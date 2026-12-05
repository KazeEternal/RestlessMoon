# Why Fuse hangs on "Downloading data" (EBOOT decompile, 2026-12-01)

Source: Ghidra 12.2 decompile of `EBOOT.elf` (BLUS31040), PowerPC 64 BE, TOC r2 = 0x015a6858.
The raw decompiler output is not part of this repository. Only the findings are described here.

## The lobby gate — `FUN_0028e6b0` (lobby per-frame update)

While lobby state == `0x12` (downloading data):

```
A = byte 0x0185f18a   // telemetry: requests sent
B = byte 0x0185f189   // telemetry: done
C = int  0x0185f18c   // telemetry: opt-in result (1 YES, 2 NO, 3 unknown, 0 error)
DS = int 0x0185c1c0   // DataShare grant status (0 unknown,1 error,2 checked,3 unchecked)

if (DS == 3)                         -> state 0x0e (data-share consent screen)
else if (!A || !B || C != 3) {
    if (DS > 0 && (!A || B) && (D || !flag))  -> state 0x13   // ADVANCE
} else FUN_005ab9d4(0)              // C == 3: save telemetryOptIn, then advance
```

So the lobby needs DataShare > 0 **and** the telemetry module to finish (B = 1).

## DataShare — fine already

`FUN_0059b360` (DataShare::CheckStatus) sends Util 0x0A userSettingsLoad KEY=`DATASHARE_CHECK_DONE`.
Callback `FUN_0059b7b0`: err 0 -> DS=2 CHECKED; err 0x00C80009 -> DS=3 UNCHECKED (consent prompt); other -> 1.

## Telemetry module — the actual blocker

`FUN_005ab63c` (init) sets A=1 and sends two requests:

1. Util 0x05 getTelemetryServer -> callback `FUN_005ab450`. On success it sets
   `0x0185f190` = 1/2/3 by checking the console country against two country lists
   in the response. With empty lists it gives 3. On error: C=0, B=1.
2. Util 0x0A userSettingsLoad KEY=`telemetryOptIn` -> callback `FUN_005ab528`:
   - error 0x00C80009 (not found) or a null DATA -> `0x0185f194` = 3
   - DATA == "YES" -> 1, DATA == "NO" -> 2
   - **any other DATA (e.g. "" from an empty reply) -> stays 0**
   - other error -> C=0, B=1

B is set only when both `0x0185f190` and `0x0185f194` are non-zero, or when either
callback fails. Our empty-success reply to the telemetryOptIn load left `0x0185f194`
at 0. So B was never set, and the lobby sat in state 0x12 forever.

## Fix (server)

Answer Util 0x0A userSettingsLoad for `telemetryOptIn` with `DATA="NO"`. That gives
`0x0185f194`=2, then B=1 and C=2, and the lobby advances to state 0x13.
Alternatives: return error 0x00C80009 (not found), which gives 3 and makes the client
save "NO" via Util 0x0B and then advance, or return any other error.
