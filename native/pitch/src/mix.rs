//! Interleaved stereo. The caller supplies gated mic, original music and a
//! pre-aligned audience track. Keep all history local to one render stream.
#[repr(C)]
struct Line<const N: usize> {
    values: [f32; N],
    pos: usize,
    filtered: f32,
}
impl<const N: usize> Line<N> {
    fn read(&mut self, d: f32) -> f32 {
        let x = self.values[self.pos] * (1. - d) + self.filtered * d;
        self.filtered = if x.abs() < 1e-12 { 0. } else { x };
        self.filtered
    }
    fn write(&mut self, x: f32) {
        self.values[self.pos] = x;
        self.pos = (self.pos + 1) % N;
    }
}

#[repr(C)]
struct Reverb {
    a: Line<1429>,
    b: Line<1789>,
    c: Line<2131>,
    d: Line<2593>,
    preset: i32,
    level: f32,
    left: f32,
    wet_l: f32,
    wet_r: f32,
    right: u32,
}
impl Reverb {
    fn process(&mut self, x: f32, target: f32, damping: f32, gain: f32) -> f32 {
        if self.right == 0 {
            self.right = 1;
            self.left = x;
            self.level += (target - self.level) * 0.002;
            return self.wet_l * self.level;
        }
        self.right = 0;
        let out = self.wet_r * self.level;
        let (a, b, c, d) = (
            self.a.read(damping),
            self.b.read(damping),
            self.c.read(damping),
            self.d.read(damping),
        );
        let (sum, diff, low, side) = (a + b, a - b, c + d, c - d);
        let (mid, pan) = ((self.left + x) * 0.25, (self.left - x) * 0.25);
        self.a.write(mid + gain * (sum + low));
        self.b.write(pan + gain * (diff + side));
        self.c.write(mid + gain * (sum - low));
        self.d.write(-pan + gain * (diff - side));
        self.wet_l = (a + b - c + d) * 0.5;
        self.wet_r = (a - b + c - d) * 0.5;
        out
    }
}

#[repr(C)]
struct Mixer {
    echo: [f32; 19200],
    pos: usize,
    room: Reverb,
}
#[repr(C)]
pub struct Params {
    mic: f32,
    backing: f32,
    monitor: f32,
    master: f32,
    echo: f32,
    boost: f32,
    release: f32,
    limiter: f32,
    preset: i32,
    strength: i32,
    flags: u32,
    mic_peak: f32,
    music_peak: f32,
    output_peak: f32,
    limited: u32,
}
fn finite(x: f32) -> f32 {
    if x.is_finite() {
        x
    } else {
        0.
    }
}
fn clip(x: f32) -> f32 {
    finite(x).clamp(-1., 1.)
}

impl Mixer {
    fn render(
        &mut self,
        p: &mut Params,
        mic: &mut [f32],
        music: &[f32],
        dry: &mut [f32],
        out: &mut [f32],
    ) {
        let muted = p.flags & 1 != 0;
        let preset = if !muted && (1..=3).contains(&p.preset) && p.strength > 0 {
            p.preset
        } else {
            0
        };
        if self.room.preset != preset {
            // All fields are integers or floats, and zero is a valid empty delay line.
            unsafe {
                std::ptr::write_bytes(&mut self.room, 0, 1);
            }
            self.room.preset = preset;
        }
        let (damping, gain) = match preset {
            1 => (0.45, 0.24),
            2 => (0.34, 0.35),
            3 => (0.27, 0.43),
            _ => (0., 0.),
        };
        let target = p.strength.clamp(0, 100) as f32 * 0.004;
        for i in 0..mic.len() {
            let mut x = finite(mic[i]) * p.mic;
            if p.flags & 16 != 0 {
                if i % 2 == 0 {
                    let mut peak = (x * p.boost).abs();
                    if i + 1 < mic.len() {
                        peak = peak.max((finite(mic[i + 1]) * p.mic * p.boost).abs());
                    }
                    let limit = if peak > 0.98 { 0.98 / peak } else { 1. };
                    p.limiter = limit.min(1. - (1. - p.limiter) * p.release);
                    if p.limiter < 0.999 {
                        p.limited |= 2;
                    }
                }
                x *= p.boost * p.limiter;
            }
            dry[i] = if muted { 0. } else { clip(x) };
            let wet = self.echo[self.pos];
            self.echo[self.pos] = if !muted && p.echo > 0. {
                x + wet * 0.25
            } else {
                0.
            };
            self.pos = (self.pos + 1) % self.echo.len();
            let mut voice = if muted { 0. } else { x + wet * p.echo };
            if preset != 0 {
                voice += self.room.process(dry[i], target, damping, gain);
            }
            let backing = if p.flags & 2 != 0 {
                0.
            } else {
                out[i] * p.backing
            };
            let mixed = (voice + backing) * p.master;
            if mixed.abs() > 1. {
                p.limited |= 1;
            }
            out[i] = clip(mixed);
            let mine = if p.flags & 4 != 0 {
                voice * p.master
            } else {
                0.
            };
            let track = if p.flags & 8 != 0 {
                finite(music[i]) * p.monitor
            } else {
                0.
            };
            mic[i] = clip(mine + track);
            p.mic_peak = p.mic_peak.max(voice.abs());
            p.music_peak = p.music_peak.max(backing.abs());
            p.output_peak = p.output_peak.max(out[i].abs());
        }
    }
}

#[no_mangle]
pub extern "C" fn km_mix_v1_size() -> usize {
    std::mem::size_of::<Mixer>()
}

/// # Safety
/// State is zero initialized on first use. All six buffers must be aligned,
/// pinned, nonoverlapping and valid for their declared sizes for this call.
#[no_mangle]
pub unsafe extern "C" fn km_mix_v1_run(
    state: *mut u64,
    size: usize,
    p: *mut Params,
    params_size: usize,
    mic: *mut f32,
    music: *const f32,
    dry: *mut f32,
    out: *mut f32,
    count: usize,
) -> i32 {
    if size != km_mix_v1_size()
        || params_size != std::mem::size_of::<Params>()
        || state.is_null()
        || !state.is_aligned()
        || p.is_null()
        || !p.is_aligned()
        || count > i32::MAX as usize
        || [mic as *const f32, music, dry, out]
            .iter()
            .any(|&x| x.is_null() || !x.is_aligned())
    {
        return 0;
    }
    std::panic::catch_unwind(|| {
        use std::slice::{from_raw_parts, from_raw_parts_mut};
        let engine = &mut *state.cast::<Mixer>();
        engine.render(
            &mut *p,
            from_raw_parts_mut(mic, count),
            from_raw_parts(music, count),
            from_raw_parts_mut(dry, count),
            from_raw_parts_mut(out, count),
        );
        1
    })
    .unwrap_or(0)
}
