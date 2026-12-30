// Darwin arm64. The caller has resolved and verified the FM27 image.
// Preserve the four original arguments and the caller's return address.
// FM's raw score loop expects its resolved input table in x10.
.text
.p2align 2
.globl _aiwb_score
_aiwb_score:
    mov x10, x4
    br x5

// FM27 27.2.1.2536568. Read the IWB phase test independently of its
// cached DM allocation. The original epilogue restores these four registers.
// x0 player, x1 team, x2 match, x3 point, x4 context, w5 slot, x6 timing.
.p2align 2
.globl _aiwb_timing
_aiwb_timing:
    stp x20, x19, [sp, #-32]!
    stp x29, x30, [sp, #16]
    add x29, sp, #16
    mov x10, x1
    mov x8, x2
    mov w19, w5
    br x6
