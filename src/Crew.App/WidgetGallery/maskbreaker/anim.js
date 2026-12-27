// How Maskbreaker's fighters move. A pose says where each limb points (x their left, y up, z ahead); a move is a few poses on
// the frames of its blows (fighters.js), so what is seen is what hits. Poses are worked out once per fighter, then blended.
// Loaded by index.html (window.MaskAnim, after look.js and sim.js).
(function () {
  const L = MaskLook, S = MaskSim, D = MaskFighters, { F, ST } = S, T3 = THREE, { V } = L, cl = (v, a = 0, b = 1) => Math.min(b, Math.max(a, v));
  const SHORT = { aL: "armL", fL: "foreL", aR: "armR", fR: "foreR", tL: "thighL", sL: "shinL", tR: "thighR", sR: "shinR", oL: "footL", oR: "footR", hL: "handL", hR: "handR" };
  // t: turns of hips, spine, chest, neck, head in degrees (x bows, y turns to their left, z tips); z: how far the body moves ahead; up: off the ground; sp: spin; k: fists
  const LEGS = {
    wide: { tL: [.3, -.72, .68], sL: [.05, -.96, -.3], tR: [-.6, -.76, -.2], sR: [-.25, -.8, -.6], oL: [.05, -.3, 1], oR: [-.55, -.45, .7] },
    lunge: { tL: [.12, -.62, .82], sL: [0, -.98, -.1], tR: [-.3, -.72, -.66], sR: [-.12, -.6, -.85], oL: [0, -.25, 1], oR: [-.4, -.75, .6] },
    step: { tL: [.2, -.66, .74], sL: [.03, -.99, -.1], tR: [-.35, -.8, -.45], sR: [-.18, -.66, -.75], oL: [0, -.25, 1], oR: [-.4, -.8, .5] },
    low: { tL: [.62, -.12, .78], sL: [.05, -.95, -.42], tR: [-.8, -.3, .2], sR: [-.12, -.62, -.8], oL: [.1, -.25, 1], oR: [-.5, -.7, .5] },
    tuck: { tL: [.25, .1, 1], sL: [.05, -.85, -.6], tR: [-.35, -.35, .8], sR: [-.1, -.6, -.85], oL: [0, -.6, .8], oR: [0, -.8, .5] },
    tall: { tL: [.2, -.95, .25], sL: [.05, -1, .02], tR: [-.35, -.92, -.18], sR: [-.12, -.96, -.3], oL: [0, -.5, 1], oR: [-.4, -.75, .6] },
    air: { tL: [.35, -.2, .9], sL: [.2, -.4, .7], tR: [-.4, -.1, .8], sR: [-.2, -.7, .3], oL: [0, .1, 1], oR: [0, .1, 1] },
  };
  const G = { aL: [.25, -.62, .75], fL: [-.1, .55, .85], aR: [-.55, -.8, .25], fR: [.12, .55, .8] }, t = (hips, spine, chest, neck, head) => ({ t: { hips, spine, chest, neck, head } });
  const P = {
    crouch: { ...LEGS.low, ...G, ...t([24, -34, 0], [16, 6, 0], [10, 8, 0], [-14, 8, 0], [-22, 12, 0]) },
    crouch2: { ...LEGS.low, ...G, ...t([26, -34, 0], [18, 6, 0], [11, 8, 0], [-14, 8, 0], [-24, 12, 0]) },
    block: { ...LEGS.wide, aL: [.12, .02, 1], fL: [-.35, 1, .1], aR: [-.1, -.1, 1], fR: [.35, 1, .15], ...t([6, -26, 0], [16, 4, 0], [14, 6, 0], [6, 6, 0], [6, 8, 0]) },
    blocked: { ...LEGS.wide, z: -.5, aL: [.12, .1, .9], fL: [-.4, 1, -.1], aR: [-.1, 0, .9], fR: [.4, 1, 0], ...t([-6, -26, 0], [8, 4, 0], [10, 6, 0], [8, 6, 0], [10, 8, 0]) },
    lowblock: { ...LEGS.low, aL: [.15, -.1, 1], fL: [-.35, 1, .2], aR: [-.12, -.2, 1], fR: [.35, 1, .2], ...t([26, -26, 0], [20, 4, 0], [16, 6, 0], [-4, 6, 0], [-6, 8, 0]) },
    lowblocked: { ...LEGS.low, z: -.4, aL: [.15, 0, .9], fL: [-.4, 1, 0], aR: [-.12, -.1, .9], fR: [.4, 1, .1], ...t([16, -26, 0], [14, 4, 0], [12, 6, 0], [0, 6, 0], [0, 8, 0]) },
    squat: { ...LEGS.low, aL: [.5, -.8, -.4], fL: [.2, -.7, .5], aR: [-.5, -.8, -.5], fR: [-.2, -.7, .4], ...t([26, -30, 0], [14, 4, 0], [8, 6, 0], [-14, 6, 0], [-20, 10, 0]) },
    jump: { ...LEGS.tuck, aL: [.6, .1, .6], fL: [.1, .8, .5], aR: [-.8, -.2, .2], fR: [-.1, .4, .8], ...t([10, -30, 0], [10, 4, 0], [6, 6, 0], [-8, 6, 0], [-10, 10, 0]) },
    drop: { ...LEGS.tall, aL: [.9, .2, .3], fL: [.4, .6, .5], aR: [-.9, .2, .1], fR: [-.4, .5, .5], ...t([4, -30, 0], [6, 4, 0], [4, 6, 0], [-4, 6, 0], [-4, 10, 0]) },
    dash: { ...LEGS.lunge, ...G, ...t([22, -30, 0], [10, 4, 0], [6, 6, 0], [-14, 6, 0], [-14, 10, 0]) },
    hop: { ...LEGS.tall, tL: [.2, -.8, .6], ...G, ...t([-10, -34, 0], [-2, 4, 0], [2, 6, 0], [2, 6, 0], [2, 10, 0]) },
    hurtHigh: { ...LEGS.wide, z: -.6, aL: [.75, -.55, .35], fL: [.4, -.1, .9], aR: [-.8, -.5, .2], fR: [-.4, .1, .9], k: .6, ...t([-8, -6, -2], [-12, 12, -4], [-12, 14, -6], [-10, 14, -4], [-16, 26, -14]) },
    hurtLow: { ...LEGS.wide, z: -.9, aL: [.35, -.75, .6], fL: [-.5, -.35, .8], aR: [-.3, -.8, .55], fR: [.55, -.3, .75], k: .7, ...t([30, -16, 0], [24, 4, 0], [20, 6, 0], [8, 6, 0], [14, 8, 0]) },
    reel: { ...LEGS.wide, aL: [.55, -.6, .55], fL: [-.55, .8, .35], aR: [-.9, -.4, -.1], fR: [-.5, -.5, .6], k: .3, ...t([-4, 10, 5], [-6, 10, 6], [-4, 8, 6], [14, 6, 8], [26, 10, 12]) },
    reel2: { ...LEGS.step, aL: [.5, -.6, .6], fL: [-.6, .8, .3], aR: [-.8, -.6, .1], fR: [-.4, -.7, .4], k: .3, ...t([12, -20, -6], [10, 0, -6], [8, 2, -4], [14, 6, -6], [22, 10, -10]) },
    fall: { ...LEGS.air, aL: [.7, .5, .6], fL: [.4, .6, .8], aR: [-.8, .3, .5], fR: [-.4, .5, .8], k: .3, ...t([-52, -8, 0], [-6, 4, 0], [-8, 4, 0], [10, 4, 0], [16, 6, 0]) },
    fall2: { ...LEGS.air, tL: [.3, .45, .8], sL: [.2, .1, 1], tR: [-.35, .3, .9], sR: [-.2, -.3, .9], aL: [.8, .6, -.1], fL: [.5, .8, .2], aR: [-.9, .4, -.1], fR: [-.5, .7, .3], k: .3, ...t([-84, -8, 0], [-4, 4, 0], [-4, 4, 0], [14, 4, 0], [20, 6, 0]) },
    down: { tL: [.2, .12, 1], sL: [.1, -.25, 1], tR: [-.3, .5, .9], sR: [-.15, -.75, .7], oL: [.2, .8, .5], oR: [-.2, -.2, 1], aL: [.95, -.05, -.2], fL: [.7, .05, .5], aR: [-.9, -.05, .3], fR: [-.5, .1, .85], k: .35, ...t([-90, -6, 0], [2, 4, 0], [0, 4, 0], [6, 4, 0], [4, 26, 0]) },
    rise: { tL: [.45, .1, .9], sL: [.05, -1, -.1], tR: [-.35, -.8, .15], sR: [-.12, -.12, -1], oL: [.05, -.2, 1], oR: [-.1, -.9, -.3], aL: [.2, -.5, .85], fL: [-.1, -.6, .7], aR: [-.6, -.8, .1], fR: [-.1, -.8, .5], ...t([34, -20, 0], [16, 4, 0], [10, 6, 0], [-14, 6, 0], [-20, 10, 0]) },
    held: { tL: [.25, -.9, .3], sL: [.1, -.8, -.6], tR: [-.3, -.95, -.05], sR: [-.15, -.8, -.7], oL: [0, -.8, .5], oR: [0, -.9, .3], aL: [.45, -.1, .85], fL: [-.55, .75, .3], aR: [-.45, -.15, .85], fR: [.55, .7, .3], k: .8, ...t([-14, 0, 0], [-4, 0, 0], [-6, 0, 0], [-10, 0, 0], [-22, 0, 8]) },
    win: { ...LEGS.tall, aL: [.45, -.85, .1], fL: [.25, -.8, .5], aR: [-.35, .95, .1], fR: [.05, 1, .05], ...t([-2, -20, 0], [-6, 4, 0], [-8, 6, 0], [-4, 6, 0], [-10, 12, 0]) },
    lose: { tL: [.45, .1, .9], sL: [.05, -1, -.1], tR: [-.35, -.8, .15], sR: [-.12, -.12, -1], oL: [.05, -.2, 1], oR: [-.1, -.9, -.3], aL: [.3, -.8, .5], fL: [-.1, -.7, .6], aR: [-.35, -.9, .3], fR: [-.05, -.95, .3], k: .4, ...t([20, -14, 0], [22, 4, 0], [20, 4, 0], [22, 2, 0], [24, 4, 0]) },
    // blows of the hands
    jab0: { ...LEGS.wide, ...G, aL: [.35, -.75, .2], fL: [-.05, .4, .9], ...t([4, -26, 0], [8, 8, 0], [6, 14, 0], [-4, 4, 0], [-6, 4, 0]) },
    jab: { ...LEGS.step, z: .9, ...G, aL: [.02, .1, 1], fL: [-.03, .12, 1], ...t([10, -46, 0], [8, -10, 0], [4, -14, 0], [-4, 26, 0], [-8, 30, 0]) },
    cross0: { ...LEGS.wide, ...G, aR: [-.8, -.45, -.4], fR: [-.05, .3, 1], ...t([4, -56, 0], [8, -8, 0], [6, -8, 0], [-4, 26, 0], [-6, 30, 0]) },
    cross: { ...LEGS.lunge, z: 1.3, aL: [.5, -.7, .3], fL: [-.2, .6, .7], aR: [-.02, .14, 1], fR: [.04, .12, 1], ...t([12, 8, 0], [8, 14, 0], [4, 16, 0], [-4, -14, 0], [-8, -14, 0]) },
    hook0: { ...LEGS.wide, aL: [.9, -.35, -.35], fL: [.35, .2, .9], aR: [-.4, -.75, .4], fR: [.2, .8, .6], ...t([12, 14, 4], [8, 14, 0], [6, 16, 0], [-6, -20, 0], [-8, -16, 0]) },
    hook: { ...LEGS.step, z: 1.5, aL: [.35, .12, 1], fL: [-1, .12, .25], aR: [-.4, -.75, .4], fR: [.2, .8, .6], ...t([10, -52, 0], [8, -18, 0], [4, -20, 0], [-4, 34, 0], [-8, 34, 0]) },
    hookEnd: { ...LEGS.step, z: 1.5, aL: [-.35, .05, .95], fL: [-1, 0, -.25], aR: [-.4, -.75, .4], fR: [.2, .8, .6], ...t([14, -72, 0], [8, -22, 0], [4, -22, 0], [-4, 44, 0], [-8, 44, 0]) },
    heavy0: { ...LEGS.wide, z: -.7, aL: [.3, -.1, .95], fL: [-.1, .7, .7], aR: [-.85, .15, -.65], fR: [-.1, .75, .45], ...t([-4, -72, 0], [4, -14, 0], [2, -16, 0], [0, 38, 0], [-2, 40, 0]) },
    heavy: { ...LEGS.lunge, z: 2.0, aL: [.7, -.55, -.2], fL: [.2, .1, .9], aR: [.02, .2, 1], fR: [.12, .06, 1], ...t([20, 20, 0], [10, 18, 0], [6, 18, 0], [-10, -22, 0], [-14, -20, 0]) },
    heavyEnd: { ...LEGS.lunge, z: 2.1, aL: [.7, -.55, -.2], fL: [.2, .1, .9], aR: [.45, -.15, .9], fR: [.75, -.2, .6], ...t([26, 38, 0], [12, 20, 0], [8, 20, 0], [-12, -30, 0], [-14, -26, 0]) },
    upper0: { ...LEGS.low, aL: [.3, -.5, .8], fL: [-.1, .7, .7], aR: [-.5, -.85, -.25], fR: [-.1, -.35, .95], ...t([32, -60, 0], [16, -8, 0], [10, -8, 0], [-16, 26, 0], [-20, 28, 0]) },
    upper: { ...LEGS.tall, z: 1.5, tR: [-.25, -.85, -.5], sR: [-.1, -.8, -.6], aL: [.6, -.75, -.1], fL: [.1, .1, 1], aR: [-.05, .8, .65], fR: [.06, 1, .12], ...t([-6, 14, 0], [-6, 14, 0], [-10, 12, 0], [-6, -14, 0], [-14, -14, 0]) },
    over0: { ...LEGS.wide, z: -.4, aL: [.35, .5, .8], fL: [-.1, .9, .4], aR: [-.45, .95, -.35], fR: [.1, .55, -.85], ...t([-14, -50, 0], [-8, -8, 0], [-10, -8, 0], [6, 22, 0], [4, 24, 0]) },
    over: { ...LEGS.lunge, z: 1.5, aL: [.6, -.7, -.3], fL: [.2, -.1, 1], aR: [-.02, .02, 1], fR: [.05, -.42, .92], ...t([30, 10, 0], [16, 12, 0], [10, 12, 0], [-16, -14, 0], [-20, -12, 0]) },
    cjab0: { ...LEGS.low, ...G, ...t([26, -26, 0], [16, 8, 0], [10, 10, 0], [-14, 6, 0], [-22, 8, 0]) }, cjab: { ...LEGS.low, z: .7, ...G, aL: [.02, .02, 1], fL: [-.02, .02, 1], ...t([30, -46, 0], [16, -6, 0], [10, -8, 0], [-14, 22, 0], [-24, 26, 0]) },
    apunch: { ...LEGS.tuck, aL: [.7, .1, -.3], fL: [.2, .5, .7], aR: [-.05, -.4, .95], fR: [.05, -.45, .9], ...t([30, 0, 0], [14, 12, 0], [10, 14, 0], [-10, -10, 0], [-18, -8, 0]) },
    // of the legs
    kick0: { tL: [.1, -1, .1], sL: [0, -1, -.06], oL: [.6, -.3, .8], tR: [-.45, .1, .85], sR: [-.3, -.55, -.75], oR: [0, -.8, .5], aL: [.4, -.55, .7], fL: [-.1, .8, .5], aR: [-.6, -.75, .1], fR: [.05, .5, .8], ...t([-6, 6, 4], [4, 6, 0], [6, 6, 0], [-2, -6, 0], [-4, -6, 0]) },
    kick: { z: 1.2, tL: [.08, -1, .06], sL: [0, -1, -.04], oL: [.9, -.25, .1], tR: [-.05, .52, 1], sR: [.1, .62, 1], oR: [.55, .55, .6], aL: [.6, -.6, .3], fL: [-.1, .7, .6], aR: [-.85, -.4, -.3], fR: [-.4, -.5, .4], ...t([-24, 50, 10], [2, 6, 0], [8, 2, 0], [6, -26, 0], [10, -26, -4]) },
    knee: { z: 1.6, tL: [.1, -.97, -.2], sL: [.02, -.9, -.4], oL: [.2, -.8, .6], tR: [-.08, .42, .95], sR: [-.05, -.95, -.35], oR: [0, -.95, .2], aL: [.25, -.35, .9], fL: [-.1, -.35, .9], aR: [-.3, -.4, .85], fR: [.1, -.3, .95], ...t([-8, 18, 0], [6, 4, 0], [10, 0, 0], [0, -8, 0], [0, -8, 0]) },
    sweep0: { ...LEGS.low, ...G, sp: -20, ...t([30, -60, 0], [16, 0, 0], [10, 0, 0], [-14, 26, 0], [-20, 28, 0]) },
    sweep: { z: .9, tL: [.55, -.15, .7], sL: [0, -.85, -.6], oL: [.4, -.5, .8], tR: [-.05, -.4, 1], sR: [.1, -.33, 1], oR: [.6, .1, .7], aL: [.5, -.4, .8], fL: [-.1, .7, .6], aR: [-.8, -.7, -.4], fR: [-.3, -.95, .1], k: .6, ...t([4, 44, 0], [18, 8, 0], [12, 4, 0], [-6, -20, 0], [-10, -22, 0]) },
    akick: { tL: [.35, .2, .85], sL: [.05, -.75, -.7], oL: [0, -.7, .6], tR: [-.05, -.3, 1], sR: [.02, -.34, 1], oR: [0, .1, 1], aL: [.8, .1, .1], fL: [.2, .6, .7], aR: [-.8, -.1, -.4], fR: [-.3, .3, .8], ...t([-18, 24, 0], [8, 4, 0], [8, 4, 0], [2, -12, 0], [4, -12, 0]) },
    // hold, lift, slam
    grab0: { ...LEGS.wide, z: .3, aL: [.5, -.3, .8], fL: [.1, .3, 1], aR: [-.5, -.3, .8], fR: [-.1, .3, 1], k: .1, ...t([14, -16, 0], [8, 2, 0], [6, 4, 0], [-8, 4, 0], [-10, 6, 0]) },
    grab: { ...LEGS.step, z: 1.6, aL: [.12, .2, 1], fL: [-.12, .25, 1], aR: [-.12, .2, 1], fR: [.1, .25, 1], k: .55, ...t([14, -6, 0], [6, 2, 0], [4, 2, 0], [-8, 2, 0], [-8, 2, 0]) },
    lift: { ...LEGS.wide, z: 1.0, aL: [.1, .62, .85], fL: [-.14, .7, .8], aR: [-.1, .62, .85], fR: [.14, .7, .8], k: .75, ...t([-6, -6, 0], [-4, 2, 0], [-6, 2, 0], [-6, 2, 0], [-10, 2, 0]) },
    slam: { ...LEGS.low, z: 1.6, aL: [.12, -.5, .85], fL: [-.1, -.55, .85], aR: [-.12, -.5, .85], fR: [.1, -.55, .85], k: .75, ...t([36, -6, 0], [20, 2, 0], [14, 2, 0], [-18, 2, 0], [-22, 2, 0]) },
    // specials
    sun0: { ...LEGS.low, z: -.6, aL: [.7, -.55, -.5], fL: [.05, .1, 1], aR: [-.2, -.2, .95], fR: [.2, .7, .7], ...t([20, 24, 0], [12, 16, 0], [8, 18, 0], [-10, -26, 0], [-14, -22, 0]) },
    sun: { ...LEGS.lunge, z: 1.9, aL: [0, .3, 1], fL: [-.02, .42, 1], aR: [-.75, -.6, -.2], fR: [-.1, .55, .8], ...t([12, -30, 0], [6, -14, 0], [2, -16, 0], [0, 22, 0], [-6, 22, 0]) },
    cross_: { ...LEGS.low, tL: [.5, -.4, .75], aL: [.05, .1, 1], fL: [-.75, .8, .1], aR: [-.05, -.02, 1], fR: [.75, .8, .15], ...t([8, -10, 0], [10, 2, 0], [8, 2, 0], [2, 2, 0], [2, 2, 0]) },
    axe0: { tL: [.2, -.7, .3], sL: [.05, -.6, -.8], oL: [0, -.8, .5], tR: [-.05, .85, .6], sR: [.02, .95, .5], oR: [0, .9, -.3], aL: [.85, .3, .2], fL: [.5, .7, .5], aR: [-.85, .2, .1], fR: [-.5, .6, .5], ...t([-20, 12, 0], [-4, 4, 0], [2, 4, 0], [8, -6, 0], [10, -6, 0]) },
    axe: { ...LEGS.low, z: 1.2, tR: [-.05, -.45, 1], sR: [.02, -.5, 1], oR: [0, .1, 1], aL: [.8, -.4, -.2], fL: [.3, .2, .9], aR: [-.85, -.3, -.3], fR: [-.4, .3, .8], ...t([26, 12, 0], [14, 4, 0], [10, 4, 0], [-10, -6, 0], [-14, -6, 0]) },
    throw0: { ...LEGS.wide, z: -.6, aL: [.2, -.1, 1], fL: [0, .3, 1], aR: [-.85, .45, -.55], fR: [-.1, .85, -.3], k: .7, ...t([-6, -66, 0], [0, -10, 0], [0, -10, 0], [0, 32, 0], [0, 34, 0]) },
    throw: { ...LEGS.lunge, z: 1.4, aL: [.65, -.7, -.1], fL: [.1, .2, 1], aR: [-.02, .1, 1], fR: [0, .08, 1], k: .35, ...t([16, 12, 0], [8, 14, 0], [4, 14, 0], [-8, -14, 0], [-12, -14, 0]) },
    pull: { ...LEGS.wide, z: -1, aL: [.1, -.35, .95], fL: [-.1, .1, 1], aR: [-.8, -.4, -.35], fR: [0, .15, 1], ...t([-12, -54, 0], [-4, -8, 0], [-2, -8, 0], [2, 26, 0], [0, 28, 0]) },
    both0: { ...LEGS.tall, aL: [.3, 1, -.1], fL: [-.25, .75, -.6], aR: [-.3, 1, -.1], fR: [.25, .75, -.6], ...t([-14, -6, 0], [-10, 2, 0], [-10, 2, 0], [8, 2, 0], [4, 2, 0]) },
    both: { ...LEGS.low, z: 1.2, aL: [.18, -.75, .7], fL: [-.15, -.85, .6], aR: [-.18, -.75, .7], fR: [.15, -.85, .6], ...t([48, -6, 0], [26, 2, 0], [16, 2, 0], [-24, 2, 0], [-28, 2, 0]) },
    flick0: { ...LEGS.wide, aL: [-.35, -.1, .9], fL: [-1, .55, -.1], aR: [-.6, -.8, .1], fR: [.05, .4, .9], kL: .3, ...t([6, 10, 0], [6, 12, 0], [4, 14, 0], [-4, -16, 0], [-6, -14, 0]) },
    flick: { ...LEGS.step, z: 1, aL: [.3, .15, 1], fL: [.25, .12, 1], aR: [-.7, -.7, -.1], fR: [-.1, .3, .9], kL: .05, ...t([8, -56, 0], [6, -14, 0], [2, -14, 0], [-4, 34, 0], [-6, 34, 0]) },
    side: { z: 2.6, tL: [.12, -.8, -.55], sL: [.02, -.9, -.35], oL: [.8, -.4, .3], tR: [-.05, .06, 1], sR: [0, .05, 1], oR: [.5, .6, .5], aL: [.6, -.3, -.6], fL: [.2, .5, .5], aR: [-.55, -.2, .4], fR: [-.1, .7, .5], ...t([-34, 60, 0], [6, 0, 0], [10, 0, 0], [10, -30, 0], [16, -30, 0]) },
    lotus: { up: 1.6, sp: 200, tL: [.1, -.5, .3], sL: [0, -.6, -.6], oL: [0, -.8, .4], tR: [-.05, .75, .75], sR: [.02, .85, .6], oR: [0, .9, .2], aL: [.9, .1, .1], fL: [.7, .5, .3], aR: [-.9, .1, -.1], fR: [-.7, .5, .3], ...t([-22, 20, 0], [0, 0, 0], [4, 0, 0], [6, -10, 0], [6, -10, 0]) },
    lotus2: { up: 2.4, sp: 380, tL: [.05, .8, .7], sL: [0, .95, .5], oL: [0, .9, .2], tR: [-.1, -.5, .2], sR: [0, -.5, -.8], oR: [0, -.8, .4], aL: [.9, .2, .1], fL: [.7, .6, .3], aR: [-.9, .2, -.1], fR: [-.7, .6, .3], ...t([-26, -20, 0], [0, 0, 0], [4, 0, 0], [6, 10, 0], [6, 10, 0]) }, spun: { ...LEGS.wide, ...G, sp: 360, ...t([8, -34, 0], [8, 6, 0], [6, 8, 0], [-4, 8, 0], [-6, 12, 0]) },
    pounce0: { ...LEGS.low, aL: [.7, -.4, -.6], fL: [.3, -.3, .5], aR: [-.7, -.4, -.6], fR: [-.3, -.3, .5], k: .4, ...t([44, -10, 0], [20, 2, 0], [14, 2, 0], [-24, 2, 0], [-30, 2, 0]) },
    pounce: { tL: [.4, -.35, -.5], sL: [.1, -.3, -.9], oL: [0, -.7, -.5], tR: [-.4, -.4, -.4], sR: [-.1, -.2, -.95], oR: [0, -.7, -.5], aL: [.35, .5, .9], fL: [.05, -.2, 1], aR: [-.35, .5, .9], fR: [-.05, -.2, 1], k: .4, ...t([58, 0, 0], [6, 0, 0], [0, 0, 0], [-26, 0, 0], [-34, 0, 0]) },
    clawR0: { ...LEGS.wide, aR: [-.7, .75, -.1], fR: [-.2, .8, .4], aL: [.4, -.5, .7], fL: [0, .3, 1], k: .4, ...t([10, -56, 0], [10, -8, 0], [6, -8, 0], [-10, 26, 0], [-14, 28, 0]) },
    clawR: { ...LEGS.step, z: 1.2, aR: [.25, -.25, 1], fR: [.6, -.5, .65], aL: [.6, -.5, -.1], fL: [.2, .2, .9], k: .4, ...t([26, 16, 0], [12, 14, 0], [8, 14, 0], [-14, -16, 0], [-20, -16, 0]) },
    clawL: { ...LEGS.step, z: 1.5, aL: [-.25, -.25, 1], fL: [-.6, -.5, .65], aR: [-.7, .4, -.2], fR: [-.2, .8, .5], k: .4, ...t([26, -56, 0], [12, -14, 0], [8, -14, 0], [-14, 34, 0], [-20, 36, 0]) },
    gore0: { ...LEGS.low, z: .4, aL: [.7, -.5, -.6], fL: [.3, -.6, .2], aR: [-.7, -.5, -.6], fR: [-.3, -.6, .2], k: .5, ...t([56, -4, 0], [24, 0, 0], [16, 0, 0], [6, 0, 0], [18, 0, 0]) },
    gore: { ...LEGS.tall, z: 1.6, aL: [.8, -.5, -.5], fL: [.5, -.6, 0], aR: [-.8, -.5, -.5], fR: [-.5, -.6, 0], k: .5, ...t([-10, 0, 0], [-10, 0, 0], [-14, 0, 0], [-20, 0, 0], [-30, 0, 0]) },
    vanish: { ...LEGS.low, sp: 140, aL: [-.3, -.2, .9], fL: [-.8, .5, .1], aR: [.3, -.3, .9], fR: [.8, .4, .1], ...t([34, 0, 0], [22, 0, 0], [16, 0, 0], [6, 0, 0], [10, 0, 0]) },
    palm: { ...LEGS.low, z: .6, tR: [-.35, -.75, .1], sR: [-.12, -.15, -1], oR: [-.1, -.9, -.3], aR: [-.1, -.85, .6], fR: [0, -.95, .35], aL: [.5, -.2, .7], fL: [.1, .7, .6], k: .05, ...t([44, -4, 0], [22, 2, 0], [14, 2, 0], [-22, 2, 0], [-26, 2, 0]) },
    raise: { ...LEGS.wide, aL: [.55, .5, .75], fL: [.1, .85, .55], aR: [-.55, .5, .75], fR: [-.1, .85, .55], k: .25, ...t([-6, -8, 0], [-4, 2, 0], [-6, 2, 0], [-4, 2, 0], [-6, 2, 0]) },
    grow: { ...LEGS.wide, aL: [.95, .1, .25], fL: [.6, .75, .35], aR: [-.95, .1, .25], fR: [-.6, .75, .35], k: .1, ...t([-8, -4, 0], [-8, 0, 0], [-10, 0, 0], [-10, 0, 0], [-18, 0, 0]) },
  };
  const E = { out: x => 1 - (1 - x) ** 3, hit: x => x ** 2.4, soft: x => x * x * (3 - 2 * x), line: x => x };
  /** Wind up, strike on the frame the blow starts, hold while it hits, come back. */
  const blow = (w, s, end, back = .55) => m => { const h = m.hits[0], a = h ? h.at : m.shot ? m.shot.at : 12, len = h ? h.len : 5, tail = a + len + (m.all - a - len) * back; return [[Math.max(2, a * .55), w, "out"], [a, s, "hit"], [a + len + 1, end || s, "out"], [tail, end || s, "line"], [m.all, "idle", "soft"]]; };
  const chainOf = (...ps) => m => { const k = []; m.hits.forEach((h, i) => { const [w, s, e] = ps[i % ps.length], from = i ? m.hits[i - 1].at + m.hits[i - 1].len : 0; k.push([from + (h.at - from) * .6, w, "out"], [h.at, s, "hit"], [h.at + h.len, e || s, "out"]); }); const l = m.hits[m.hits.length - 1]; k.push([l.at + l.len + 12, k[k.length - 1][1], "line"], [m.all, "idle", "soft"]); return k; };
  const hold = m => { const h = m.hits[0], e = h.at + h.held; return [[h.at * .6, "grab0", "out"], [h.at, "grab", "hit"], [h.at + h.len, "grab", "line"], [h.at + 14, "lift", "soft"], [e - 5, "lift", "line"], [e, "slam", "hit"], [e + 12, "slam", "line"], [e + 24, "idle", "soft"]]; };
  const MOVE = {
    jab: blow("jab0", "jab", 0, .15), cross: blow("cross0", "cross", 0, .2), hook: blow("hook0", "hook", "hookEnd", .3), heavy: blow("heavy0", "heavy", "heavyEnd", .3), round: blow("kick0", "kick", 0, .2), knee: blow("kick0", "knee", 0, .2), cjab: m => blow("cjab0", "cjab", 0, .1)(m).map(k => k[1] === "idle" ? [k[0], "crouch", k[2]] : k), upper: blow("upper0", "upper", 0, .35), sweep: m => blow("sweep0", "sweep", 0, .25)(m).map(k => k[1] === "idle" ? [k[0], "crouch", k[2]] : k), over: blow("over0", "over", 0, .35),
    apunch: m => [[4, "over0", "out"], [6, "apunch", "hit"], [m.all, "apunch", "line"]], akick: m => [[4, "jump", "out"], [8, "akick", "hit"], [m.all, "akick", "line"]], throw: hold,
    sunstrike: blow("sun0", "sun", 0, .4), guard: m => [[3, "cross_", "out"], [28, "cross_", "line"], [m.all, "idle", "soft"]], riposte: m => [[3, "sun0", "out"], [6, "sun", "hit"], [20, "sun", "line"], [m.all, "idle", "soft"]], noonfall: m => [[6, "squat", "out"], [16, "axe0", "soft"], [20, "axe0", "line"], [25, "axe", "hit"], [38, "axe", "line"], [m.all, "idle", "soft"]],
    chain: m => [[9, "throw0", "out"], [16, "throw", "hit"], [27, "throw", "line"], [36, "pull", "out"], [46, "pull", "line"], [m.all, "idle", "soft"]], anvil: blow("both0", "both", 0, .4), shackle: hold,
    shard: blow("flick0", "flick", 0, .3), redstep: blow("kick0", "side", 0, .3), lotus: m => [[3, "squat", "out"], [8, "lotus", "line"], [20, "lotus2", "line"], [32, "spun", "soft"], [m.all, "idle", "soft"]],
    pounce: m => [[7, "pounce0", "out"], [14, "pounce", "out"], [30, "pounce", "line"], [38, "slam", "out"], [m.all, "idle", "soft"]], rake: chainOf(["clawR0", "clawR"], ["clawR", "clawL"], ["clawR0", "clawR"]), gore: blow("gore0", "gore", 0, .4),
    splinter: blow("throw0", "throw", 0, .3), blackstep: m => [[12, "vanish", "soft"], [16, "vanish", "line"], [m.all, "idle", "out"]], nighthook: blow("upper0", "upper", 0, .35), root: blow("both0", "palm", 0, .5), thorn: blow("squat", "raise", 0, .4), growth: m => [[20, "grow", "soft"], [44, "grow", "line"], [m.all, "idle", "soft"]],
    super: { tamba: chainOf(["cross0", "cross"], ["hook0", "hook", "hookEnd"], ["sun0", "sun"]), varrok: chainOf(["heavy0", "heavy", "heavyEnd"], ["over0", "over"], ["both0", "both"]), ilse: chainOf(["flick0", "flick"], ["cross0", "cross"], ["kick0", "side"], ["kick0", "kick"]), rusk: chainOf(["clawR0", "clawR"], ["clawR", "clawL"], ["clawR0", "clawR"], ["clawR", "clawL"], ["gore0", "gore"]), nyra: chainOf(["cross0", "cross"], ["hook0", "hook", "hookEnd"], ["kick0", "kick"], ["upper0", "upper"]), hollin: chainOf(["both0", "palm"], ["raise", "palm"], ["both0", "raise"]) },
  };

  // ---------- poses as numbers
  const RAD = { foot: .42, hips: 1.2, spine: 1.15, chest: 1.3, head: .95, hand: .45, shin: .5, fore: .42, arm: .8 };
  function compile(g, p) {
    const o = { fist: p.k ?? 1, turn: p.t }; for (const k in SHORT) if (p[k]) o[SHORT[k]] = p[k]; if (p.kL != null) o.fistL = p.kL; if (p.kR != null) o.fistR = p.kR; L.pose(g, o); const { list, bones } = g.userData, q = new Float32Array(list.length * 4 + 3); list.forEach((n, i) => bones[n].quaternion.toArray(q, i * 4)); q[list.length * 4] = p.z || 0; q[list.length * 4 + 1] = p.up || 0; q[list.length * 4 + 2] = p.sp || 0; return q;
  }
  /** out = a to b by t: every bone's turn, then the three plain numbers. */
  function blend(a, b, t, out) {
    const n = a.length - 3; for (let i = 0; i < n; i += 4) { let d = a[i] * b[i] + a[i + 1] * b[i + 1] + a[i + 2] * b[i + 2] + a[i + 3] * b[i + 3]; const s = d < 0 ? -1 : 1; d *= s; let u = 1 - t, v = t * s; if (d < .995) { const o = Math.acos(d), k = Math.sin(o); u = Math.sin((1 - t) * o) / k; v = Math.sin(t * o) / k * s; } let l = 0; for (let c = 0; c < 4; c++) { const x = a[i + c] * u + b[i + c] * v; out[i + c] = x; l += x * x; } l = 1 / Math.sqrt(l || 1); for (let c = 0; c < 4; c++) out[i + c] *= l; }
    for (let i = n; i < n + 3; i++) out[i] = a[i] + (b[i] - a[i]) * t; return out;
  }

  /** Moves one fighter's body (g, from MaskLook.fighter) by the match. */
  function actor(g, id) {
    const st0 = L.POSE[L.STYLE[id]], long = {}; for (const k in SHORT) if (st0[SHORT[k]]) long[k] = st0[SHORT[k]]; const own = { ...long, t: st0.turn, k: st0.fist, kL: st0.fistL, kR: st0.fistR }, low = (p, dy) => ({ ...p, t: { ...p.t, spine: p.t.spine ? [p.t.spine[0] + dy, p.t.spine[1], p.t.spine[2]] : [dy, 0, 0], chest: p.t.chest ? [p.t.chest[0] + dy, p.t.chest[1], p.t.chest[2]] : [dy, 0, 0] } });
    const all = { ...P, idle: own, idle2: { ...low(own, 5), aL: own.aL.map((v, i) => v + [.07, -.12, -.05][i]), aR: own.aR.map((v, i) => v + [-.07, -.12, .05][i]), tL: own.tL.map((v, i) => v + [.03, .1, .1][i]), sL: own.sL.map((v, i) => v + [0, .02, -.14][i]), tR: own.tR.map((v, i) => v + [-.03, .1, .06][i]), sR: own.sR.map((v, i) => v + [0, .04, -.12][i]) }, walk1: { ...own, tL: [.22, -.55, .85], sL: [.03, -.85, .25], oL: [0, .2, 1], tR: [-.45, -.85, -.25], sR: [-.2, -.75, -.65] }, walk2: { ...own, tL: [.2, -.85, .42], sL: [.03, -.97, -.25], tR: [-.35, -.72, .18], sR: [-.18, -.5, -.85], oR: [-.3, -.9, .3] } };
    const C = {}, get = n => C[n] ||= compile(g, all[n]), size = g.userData.list.length * 4 + 3, cur = new Float32Array(size), snap = new Float32Array(size), aim = new Float32Array(size), tmp = new Float32Array(size), { bones, list } = g.userData; cur.set(get("idle")); for (const n in all) get(n);
    const lowest = list.map(n => [bones[n], RAD[n.replace(/[LR]$/, "")]]).filter(x => x[1]), tips = ["footL", "footR"].map(n => [bones[n], g.userData.rest[n].tip.clone().sub(g.userData.rest[n].at)]), v = V(), M = MOVE;
    let key = "", last = 0, walk = 0, breath = 0; const A = { g, x: 0, y: 0, face: 1, jolt: 0, poses: Object.keys(all), get };
    const lines = {}, line = mv => lines[mv] ||= (() => { const m = D.F[D.index(id)].moves[mv], f = m.id === "super" ? M.super[id] : M[m.id]; return f(m); })();
    /** Puts the numbers on the bones and stands the body on the ground. */
    function show(q) {
      const n = size - 3; for (let i = 0; i < list.length; i++) bones[list[i]].quaternion.fromArray(q, i * 4); g.rotation.y = 0; g.scale.x = 1; g.position.set(0, 0, 0); bones.hips.position.set(0, 0, 0); g.updateMatrixWorld(true); let lo = 1e9; for (const [b, r] of lowest) lo = Math.min(lo, b.matrixWorld.elements[13] - r); for (const [b, t] of tips) lo = Math.min(lo, v.copy(t).applyMatrix4(b.matrixWorld).y - .3);
      bones.hips.position.set(0, -lo + q[n + 1], q[n]);
    }
    A.pose = (name, t = 1) => { blend(cur, get(name), t, cur); show(cur); };
    /** st, sf, mv…: the fighter's numbers now; dt seconds since the last picture. */
    A.update = (s, i, dt, frame, limb, foe, old = s, part = 1) => {   // old, part: the frame before, and how far between the two to draw
      const a = S.at(i), st = s[a + F.st], mv = s[a + F.mv], same = old[a + F.st] === st && old[a + F.mv] === mv && old[a + F.sf] <= s[a + F.sf], sf = same ? old[a + F.sf] + (s[a + F.sf] - old[a + F.sf]) * part : Math.max(0, s[a + F.sf] - 1 + part), kind = st <= ST.back && st !== ST.crouch ? "free" : st + ":" + mv + (st === ST.hurt || st === ST.block ? ":" + s[a + F.taken] + ":" + s[a + F.blocks] : ""); if (kind !== key || sf < last - 3 && st === ST.attack) { snap.set(cur); snap[size - 1] %= 360; key = kind; A.since = 0; } last = sf; A.since += dt * 60; const n = A.since;
      breath += dt; let soft = 0;
      const ease = (p, len, e = "out") => blend(snap, p, E[e](cl(n / len)), aim);
      if (st === ST.attack) { const k = line(mv); let f = 0, from = snap, done = false; for (const [at, name, e] of k) { if (sf < at) { blend(from, get(name), E[e](cl((sf - f) / Math.max(1, at - f))), aim); done = true; break; } f = at; from = get(name); } if (!done) aim.set(from); }
      else if (st === ST.fwd || st === ST.back) { walk += (s[a + F.vx] * s[a + F.face] / 1000) * dt * 60 / 7; const w = ((walk % 1) + 1) % 1; w < .5 ? blend(get("walk1"), get("walk2"), E.soft(w * 2), tmp) : blend(get("walk2"), get("walk1"), E.soft(w * 2 - 1), tmp); ease(tmp, 9); }
      else if (st === ST.stand) { if (s[a + F.inp] & S.B && s[S.G.phase] === S.PH.fight) ease(get("block"), 5); else { blend(get("idle"), get("idle2"), .5 + .5 * Math.sin(breath * 3.6 + i * 2), tmp); tmp[size - 3] += Math.sin(breath * 1.8 + i * 2) * .28; ease(tmp, 9); } }
      else if (st === ST.crouch) { if (s[a + F.inp] & S.B) ease(get("lowblock"), 5); else { blend(get("crouch"), get("crouch2"), .5 + .5 * Math.sin(breath * 2.3 + i), tmp); ease(tmp, 7); } }
      else if (st === ST.squat) ease(get("squat"), 4); else if (st === ST.air) { ease(get(s[a + F.vy] > -150 ? "jump" : "drop"), 10); }
      else if (st === ST.dash) ease(get("dash"), 5); else if (st === ST.hop) ease(get("hop"), 5);
      else if (st === ST.block) { const k = s[a + F.landed]; n < 4 ? ease(get(k ? "lowblocked" : "blocked"), 3) : blend(get(k ? "lowblocked" : "blocked"), get(k ? "lowblock" : "block"), E.soft(cl((n - 4) / 10)), aim); }
      else if (st === ST.hurt) { const h = get(s[a + F.landed] ? "hurtLow" : "hurtHigh"), left = s[a + F.stun]; n < 4 ? ease(h, 4) : blend(get("idle"), h, E.soft(cl(left / 14)), aim); }
      else if (st === ST.reel) { blend(get("reel"), get("reel2"), .5 + .5 * Math.sin(n * .13), tmp); ease(tmp, 7); }
      else if (st === ST.fall) { blend(get("fall"), get("fall2"), cl(.5 - s[a + F.vy] / 700), tmp); ease(tmp, 7); } else if (st === ST.down) ease(get("down"), 7); else if (st === ST.up) n < 11 ? ease(get("rise"), 11, "soft") : blend(get("rise"), get("idle"), E.soft(cl((n - 11) / 10)), aim);
      else if (st === ST.thrown) ease(get("held"), 8, "soft"); else if (st === ST.win) ease(get("win"), 30, "soft"); else if (st === ST.lose) ease(get("lose"), 40, "soft"); else ease(get("idle"), 10);
      soft = 1 - Math.exp(-dt * (st === ST.attack || st === ST.hurt || st === ST.block ? 52 : 24)); const spin = aim[size - 1]; blend(cur, aim, soft, cur); cur[size - 1] = spin; show(cur);
      // up close the body stays back, so a fist ends at their head and not behind it
      { let w = 0; if (limb) { const m = D.F[s[a]].moves[mv]; for (const h of m.hits) w = Math.max(w, cl(1 - Math.max(h.at - sf, sf - h.at - h.len - 4, 0) / 11)); } let want = 0; if (w > 0) { const o = S.at(1 - i), gap = Math.min(Math.abs(s[o + F.x] - s[a + F.x]) / 1000 + .4, foe ? Math.abs(foe.g.userData.bones[limb === "footR" && s[o + F.landed] ? "chest" : "head"].matrixWorld.elements[12] - s[a + F.x] / 1000) : 99); g.updateMatrixWorld(true); want = cl(gap - .9 - bones[limb].matrixWorld.elements[14] - (limb === "footR" ? .2 : .9), -5, .9) * w; } A.fit = (A.fit || 0) + (want - (A.fit || 0)) * (1 - Math.exp(-dt * 17)); bones.hips.position.z += A.fit; }
      // where the match says they are; a guess that was wrong is caught up smoothly
      const near = Math.abs(s[a + F.x] - old[a + F.x]) < 2500, u = near ? part : 1, x = (old[a + F.x] + (s[a + F.x] - old[a + F.x]) * u) / 1000, y = (old[a + F.y] + (s[a + F.y] - old[a + F.y]) * u) / 1000, k = 1 - Math.exp(-dt * 110); if (A.placed === undefined || Math.abs(x - A.x) > 6) { A.x = x; A.y = y; A.placed = 1; } A.x += (x - A.x) * k; A.y += (y - A.y) * k; A.face = s[a + F.face];
      // turning round takes a moment: the body swings past the camera instead of flipping
      if (A.faced && A.faced !== A.face && near) A.turn = Math.PI - (A.turn || 0); A.faced = A.face; A.turn = (A.turn || 0) * Math.exp(-dt * 17); if (A.turn < .004) A.turn = 0;
      A.jolt *= Math.exp(-dt * 14); A.shiver = (A.shiver || 0) + dt * 95; A.place(A.x + A.jolt * Math.sin(A.shiver) * .09, A.y, A.face, A.turn);
    };
    /** face 1 looks right, -1 left (mirrored, so both show their chest); off: turned towards the camera, in radians. */
    A.place = (x, y, face, off) => { g.position.set(x, y, 0); g.rotation.y = face * (Math.PI / 2 - off) + cur[size - 1] * Math.PI / 180 * face; g.scale.x = face; g.updateMatrixWorld(true); };
    A.idle = (dt, name) => { breath += dt; blend(get(name || "idle"), get(name ? name : "idle2"), .5 + .5 * Math.sin(breath * 2), aim); blend(cur, aim, 1 - Math.exp(-dt * 8), cur); show(cur); };
    A.reset = () => { key = ""; A.turn = 0; A.faced = 0; A.placed = undefined; cur.set(get("idle")); };
    return A;
  }
  self.MaskAnim = { actor, P, MOVE };
})();
