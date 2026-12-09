# Explicit Boolean PLC

The program begins with `plc boolean_v1`. Every input, intermediate and output in the program is a single Boolean. The only expression operators are `and`, `or`, and `not`, with parentheses and `true`/`false` constants. There are no functions, vectors, numeric literals, arithmetic operators, comparisons or implicit generated gates in the loader.

All comparison, selection, addition and subtraction equations are written explicitly in `TrackController.Wpf/Samples/wayside.plc`. For example, each speed-output bit uses AND/OR selection between two input bits. The comparison signal itself is the result of the preceding per-bit Boolean equations. The source contains 1,184 explicit assignments.

Outside the PLC, the C# I/O adapter encodes numeric contracts into individually named bits such as `track_limit_00` through `track_limit_47`, then decodes output bits such as `authorized_speed_00` through `authorized_speed_47`. Bit 00 is least significant. The boundary representation uses millionths of SI units and rounds downward. Grouping wires into arrays in the I/O adapter is transport bookkeeping; the interpreter evaluates only scalar Boolean gates. When a program is loaded, its assignments are translated once, in source order, into a single compiled method of exactly those AND/OR/NOT gates (no short-circuiting, no other operation), and identical source text shares one immutable compiled program. No C# comparator, selector or adder helper executes PLC control logic.

The PLC owns route interlocking, speed selection, authority accumulation, signal selection, switch protection, crossing control and closure completion. The host supplies measured facts, timestamp freshness and topology identities. Route-scan state and protection-zone state are explicitly wired between scans. Independent C# protection may reject unsafe PLC outputs; it does not supply normal positive control decisions. Each route is scanned twice per evaluation: a clearance scan with `signal_clearance` true, whose `signal_clear`/`signal_yellow` outputs may command the route's signals but whose authority is never used, and the authorization scan with `signal_clearance` false, which needs the reported proceed aspect (`signal_proceed`). A program that ignores `signal_clearance` simply never clears a signal before authority (fail-safe). Pi binaries must include this input; an older Pi rejects the program. The advanced standalone Software logic comparison mode remains separate.

The sample is longer because all gates are visible. Policy statements such as `allow_route`, `signal_clear`, `switch_move` and `crossing_close` remain readable named Boolean equations. For demonstration, the replacement hold program changes these policy equations while retaining the full explicit gate network.

Limits: 256 KiB UTF-8 source, 4,096 assignments, 512 tokens per expression, 32 nested expressions. Inputs cannot be overwritten; duplicate names, missing output bits, forward references, helper calls and non-Boolean expressions are rejected. Old permission-only and `vital_bits_v1` files are rejected. Use the updated files and matching protocol-v6 Windows/Pi binaries.

This is a tested course simulation, not a certified vital controller.


## Obstruction speed buffer

After the PLC and independent checks validate a route, the Track Controller can apply an additional zero-speed hold while retaining that route's authority. This is an independent restrictive interlock; it never grants authority the PLC withheld. The Boolean PLC source and the shared CTC/Train Model message formats are unchanged.

Starting immediately before the first occupied, closed, pending-closure, unknown or stale block ahead, the controller collects whole clear blocks backwards until their total length covers at least the current block's full length. It also enforces a braking minimum: `v² / (2 × 0.6) + v × 2 + 5` metres, using the greater of the requested speed and the highest track speed limit on the approach. The 0.6 m/s² effective deceleration is conservative against the project's 1.2 m/s² service brake and course grades (up to 5%); the delay allowance is two simulated seconds and the clearance margin is 5 m. This is a project operating envelope, not protection against arbitrary brake failure or a new obstruction inside the distance already needed to stop.

The largest buffer requirement seen for that train/obstruction is retained until the obstruction clears, so entry into a shorter block cannot release the hold prematurely. A CTC request normally ends just before the obstruction: the controller also checks the unambiguous next connection beyond that request, respecting switch direction. An unrelated switch branch does not create a buffer.

The buffer applies a zero command in its blocks and in prepared next-block codes. The clear buffer remains protected by the original authority, keeping reservations, CTC tracking and handoffs valid. The actual obstruction is never included. Renewals preserve the hold; clear feedback releases it without permanently capping a successor's speed at zero. Normal watchdog, lease, switch, crossing and PLC vetoes still withdraw authority as before.

`WaysideBlockStatus.AuthorizedSpeedMetersPerSecond` and the continuation's matching field retain the validated route ceiling internally. `ObstructionSpeedHold` overlays the stop; `CommandedSpeedMetersPerSecond` is the actual speed published to **both** CTC and Track Model and displayed in both Track Controller UIs. This distinction stays within the Track Controller module. No CTC or Train Controller production code changes are required.

Both the Windows Track Controller and Pi service must run protocol **13** builds so every participant understands the temporary hold. The existing original or readable WP3 PLC remains uploadable. Older Pi binaries must be rebuilt/redeployed and restarted; their version mismatch is rejected.
