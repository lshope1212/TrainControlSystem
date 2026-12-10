# Explicit Boolean PLC

The program begins with `plc boolean_v1`. Every input, intermediate and output in the program is a single Boolean. The only expression operators are `and`, `or`, and `not`, with parentheses and `true`/`false` constants. There are no functions, vectors, numeric literals, arithmetic operators or comparisons. The loader generates a complementary Boolean program for diversity checking.

All comparison, selection, addition and subtraction equations are written explicitly in `TrackController.Wpf/Samples/wayside.plc`. For example, each speed-output bit uses AND/OR selection between two input bits. The comparison signal itself is the result of the preceding per-bit Boolean equations. The source contains 1,184 explicit assignments.

Outside the PLC, the C# I/O adapter encodes numeric contracts into individually named bits such as `track_limit_00` through `track_limit_47`, then decodes output bits such as `authorized_speed_00` through `authorized_speed_47`. Bit 00 is least significant. The boundary representation uses millionths of SI units and rounds downward. Grouping wires into arrays in the I/O adapter is transport bookkeeping; the interpreter evaluates only scalar Boolean gates. When a program is loaded, its assignments are translated once, in source order, into two compiled methods: the original AND/OR/NOT gates and their De Morgan dual (no short-circuiting, no other operation), and identical source text shares one immutable compiled program. No C# comparator, selector or adder helper executes PLC control logic.

The PLC owns route interlocking, speed selection, authority accumulation, signal selection, switch protection, crossing control and closure completion. The host supplies measured facts, timestamp freshness and topology identities. Route-scan state and protection-zone state are explicitly wired between scans. Independent C# protection may reject unsafe PLC outputs; it does not supply normal positive control decisions. Each route is scanned twice per evaluation: a clearance scan with `signal_clearance` true, whose `signal_clear`/`signal_yellow` outputs may command the route's signals but whose authority is never used, and the authorization scan with `signal_clearance` false, which needs the reported proceed aspect (`signal_proceed`). A program that ignores `signal_clearance` simply never clears a signal before authority (fail-safe). Pi binaries must include this input; an older Pi rejects the program. The advanced standalone Software logic comparison mode remains separate.

The sample is longer because all gates are visible. Policy statements such as `allow_route`, `signal_clear`, `switch_move` and `crossing_close` remain readable named Boolean equations. For demonstration, the replacement hold program changes these policy equations while retaining the full explicit gate network.

## Diverse execution and agreement

Loading any valid PLC compiles two programs: its original gates and the De Morgan dual of its parsed expression tree. The second exchanges AND/OR and true/false, retains NOT and grouping, and uses complemented inputs and temporary wires in a separate array. Its outputs must be the complements of the first program's outputs. For example, `a and b` becomes `a_complement or b_complement`, producing the complemented result. Both programs run on every PLC scan on PC and Pi, before any outputs can be used.

Every movement and equipment output is compared, including every speed/authority bit. This is two-channel unanimous agreement: disagreement or an execution exception rejects the entire scan. The controller unloads the failed program, withdraws authority and continuations, commands red signals and closed crossings, and discards pending switch commands. A manual-command failure also invalidates the published snapshot immediately. Polling cannot restore the failed PLC; reload it explicitly or initialize a new controller session. Existing independent safety checks still apply after agreement.

Each territory has these two software channels regardless of its PC/Pi placement. Different territories do not act as redundant partners. The channels share the source, parser, host and input acquisition; this is logical diversity, not independent hardware or protection against every common-mode fault. Rebuild and deploy the Pi binary to enable the same voter there. Protocol version 15 requires this voter, obstruction speed holds, and bounded route preparation; older Pi binaries are rejected.

Limits: 256 KiB UTF-8 source, 4,096 assignments, 512 tokens per expression, 32 nested expressions. Inputs cannot be overwritten; duplicate names, missing output bits, forward references, helper calls and non-Boolean expressions are rejected. Old permission-only and `vital_bits_v1` files are rejected. Use matching Windows/Pi binaries; PLC diversity does not change the wire format.

This is a tested course simulation, not a certified vital controller.


## Obstruction speed buffer

After the PLC and independent checks validate a route, the Track Controller can apply an additional zero-speed hold while retaining that route's authority. This is an independent restrictive interlock; it never grants authority the PLC withheld. The Boolean PLC source and the shared CTC/Train Model message formats are unchanged.

Starting immediately before the first occupied, closed, pending-closure, unknown or stale block ahead, the controller collects whole clear blocks backwards until their total length covers at least the current block's full length. It also enforces a braking minimum: `v² / (2 × 0.6) + v × 2 + 5` metres, using the greater of the requested speed and the highest track speed limit on the approach. The 0.6 m/s² effective deceleration is conservative against the project's 1.2 m/s² service brake and course grades (up to 5%); the delay allowance is two simulated seconds and the clearance margin is 5 m. This is a project operating envelope, not protection against arbitrary brake failure or a new obstruction inside the distance already needed to stop.

The largest buffer requirement seen for that train/obstruction is retained until the obstruction clears, so entry into a shorter block cannot release the hold prematurely. A CTC request normally ends just before the obstruction: the controller also checks the unambiguous next connection beyond that request, respecting switch direction. An unrelated switch branch does not create a buffer.

The buffer applies a zero command in its blocks and in prepared next-block codes. The clear buffer remains protected by the original authority, keeping reservations, CTC tracking and handoffs valid. The actual obstruction is never included. Renewals preserve the hold; clear feedback releases it without permanently capping a successor's speed at zero. Normal watchdog, lease, switch, crossing and PLC vetoes still withdraw authority as before.

`WaysideBlockStatus.AuthorizedSpeedMetersPerSecond` and the continuation's matching field retain the validated route ceiling internally. `ObstructionSpeedHold` overlays the stop; `CommandedSpeedMetersPerSecond` is the actual speed published to **both** CTC and Track Model and displayed in both Track Controller UIs. This distinction stays within the Track Controller module. No CTC or Train Controller production code changes are required.

Both the Windows Track Controller and Pi service must run protocol **15** builds so every participant understands the temporary hold. The existing original or readable WP3 PLC remains uploadable. Older Pi binaries must be rebuilt/redeployed and restarted; their version mismatch is rejected.


## Bounded authority and equipment preparation

The controller evaluates and reserves the occupied origin plus at most five blocks ahead by default. Set `maxAuthorityBlocksAhead` (1–50) in a track-map/configuration JSON to change this limit; shared-map territory copies retain it. The distance cap is the sum of those blocks, further limited by the CTC request. PLC arithmetic and the independent output checker both enforce that cap. A full planning route may be received, but its distant tail cannot prepare switches, clear signals, reserve blocks, or close a crossing merely because it is in that tail. Local occupancy protection and obstruction braking buffers still apply.

When the last included block is a switch, the next requested block still supplies its exit direction. The switch must be aligned and confirmed before authority is granted over it. That next block is topology context only: it receives no authority, reservation, or equipment command until it enters the window. The Boolean PLC scan, software comparison mode, and independent safety guard all check this alignment, including when the requested distance ends partway through the switch block.

A switch outside the window is not prepared yet, so authority also ends before its protection zone. This prevents the train's own approach grant from locking a switch that will need to move when the window advances.

Staged handoffs retain the previously granted endpoint. Their movement scan checks only that carried distance; route preparation may ready equipment in the larger window, but an unconfirmed signal or switch beyond the carried endpoint cannot revoke the still-safe grant. After CTC observes and adopts a successful block transition, it issues a new request if its desired route extends beyond the carried grant. This advances the window through normal safety evaluation while retaining the previous grant until the replacement is evaluated. Unchanged renewals inside a block do not extend authority. A window limit alone does not force a yellow signal; an additional restriction inside the window still does.

Protocol 15 prevents an older Pi that prepares the full route from participating. Rebuild and copy the complete Pi package before reconnecting the physical controller.
