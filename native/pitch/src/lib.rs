//! Streaming 48 kHz stereo phase vocoder. One fixed workspace per stream.
mod mix;
use std::f32::consts::TAU;
const N: usize = 2048;
const H: usize = 512;
const B: usize = N / 2 + 1;

#[derive(Copy, Clone)]
#[repr(C)]
struct Complex {
    re: f32,
    im: f32,
}
const ZERO: Complex = Complex { re: 0., im: 0. };
impl Complex {
    fn mul(self, z: Self) -> Self {
        Self {
            re: self.re * z.re - self.im * z.im,
            im: self.im * z.re + self.re * z.im,
        }
    }
    fn polar(a: f32) -> Self {
        let (im, re) = a.sin_cos();
        Self { re, im }
    }
}
#[repr(C)]
struct Plan {
    window: [f32; N],
    roots: [Complex; N / 2],
    reversed: [usize; N],
}
impl Plan {
    fn init(&mut self) {
        for i in 0..N {
            self.window[i] = 0.5 - 0.5 * (TAU * i as f32 / N as f32).cos();
            self.reversed[i] = i.reverse_bits() >> (usize::BITS - N.ilog2());
            if i < N / 2 {
                self.roots[i] = Complex::polar(-TAU * i as f32 / N as f32);
            }
        }
    }
    fn fft(&self, z: &mut [Complex; N], inverse: bool) {
        for (i, &j) in self.reversed.iter().enumerate() {
            if j > i {
                z.swap(i, j);
            }
        }
        let mut width = 2;
        while width <= N {
            for block in z.chunks_exact_mut(width) {
                let (a, b) = block.split_at_mut(width / 2);
                for (i, (x, y)) in a.iter_mut().zip(b).enumerate() {
                    let mut root = self.roots[i * (N / width)];
                    if inverse {
                        root.im = -root.im;
                    }
                    let v = y.mul(root);
                    *y = Complex {
                        re: x.re - v.re,
                        im: x.im - v.im,
                    };
                    x.re += v.re;
                    x.im += v.im;
                }
            }
            width *= 2;
        }
    }
}
#[repr(C)]
struct Channel {
    input: [f32; N],
    output: [f32; N],
    previous: [f32; B],
    rotation: [f32; B],
}
#[repr(C)]
struct Scratch {
    bins: [Complex; N],
    shifted: [Complex; N],
    power: [f32; B],
}
impl Channel {
    fn step(&mut self, plan: &Plan, s: &mut Scratch, delta: f32) {
        self.output.copy_within(H.., 0);
        self.output[N - H..].fill(0.);
        for i in 0..N {
            s.bins[i] = Complex {
                re: self.input[i] * plan.window[i],
                im: 0.,
            };
        }
        self.input.copy_within(H.., 0);
        plan.fft(&mut s.bins, false);
        s.shifted.fill(ZERO);
        let hop = TAU * H as f32 / N as f32;
        for k in 0..B {
            let x = s.bins[k];
            s.power[k] = x.re * x.re + x.im * x.im;
            let phase = x.im.atan2(x.re);
            let residual = phase - self.previous[k] - hop * (k % 4) as f32;
            let advance = hop * k as f32 + residual - TAU * (residual / TAU).round();
            self.previous[k] = phase;
            let angle = self.rotation[k] + delta * advance;
            self.rotation[k] = angle - TAU * (angle / TAU).round();
        }
        // Translate each spectral peak and its Hann side lobes together.
        for k in 1..B - 1 {
            if s.power[k] < 1e-14 {
                continue;
            }
            let mut peak = k;
            for j in k.saturating_sub(3)..=(k + 3).min(B - 1) {
                if s.power[j] > s.power[peak] {
                    peak = j;
                }
            }
            let dst = k as isize + (delta * peak as f32).round() as isize;
            if dst <= 0 || dst >= (B - 1) as isize {
                continue;
            }
            let v = s.bins[k].mul(Complex::polar(self.rotation[peak]));
            let out = &mut s.shifted[dst as usize];
            out.re += v.re;
            out.im += v.im;
        }
        for i in 1..N / 2 {
            let z = s.shifted[i];
            s.shifted[N - i] = Complex {
                re: z.re,
                im: -z.im,
            };
        }
        plan.fft(&mut s.shifted, true);
        for i in 0..N {
            self.output[i] += s.shifted[i].re * plan.window[i] / (1.5 * N as f32);
        }
    }
}
#[repr(C)]
struct Engine {
    plan: Plan,
    channels: [Channel; 2],
    scratch: Scratch,
    used: usize,
    key: i32,
    delta: f32,
}
impl Engine {
    fn run(&mut self, samples: &mut [f32], key: i32) {
        if self.key != key {
            if self.key == 0 {
                self.plan.init();
            }
            for c in &mut self.channels {
                c.input.fill(0.);
                c.output.fill(0.);
                c.previous.fill(0.);
                c.rotation.fill(0.);
            }
            self.used = 0;
            self.key = key;
            self.delta = 2f32.powf(key as f32 / 12.) - 1.;
        }
        for pair in samples.chunks_exact_mut(2) {
            for (c, x) in self.channels.iter_mut().zip(pair) {
                c.input[N - H + self.used] = if x.is_finite() {
                    x.clamp(-16., 16.)
                } else {
                    0.
                };
                *x = c.output[self.used];
            }
            self.used += 1;
            if self.used == H {
                for c in &mut self.channels {
                    c.step(&self.plan, &mut self.scratch, self.delta);
                }
                self.used = 0;
            }
        }
    }
}

#[no_mangle]
pub extern "C" fn km_pitch_v1_size() -> usize {
    std::mem::size_of::<Engine>()
}

/// # Safety
/// Caller owns nonoverlapping aligned workspace (initially zero) and stereo data.
/// Both are exclusively pinned for this call. No pointer escapes.
#[no_mangle]
pub unsafe extern "C" fn km_pitch_v1_run(
    state: *mut u64,
    size: usize,
    data: *mut f32,
    count: usize,
    key: i32,
) -> i32 {
    if state.is_null()
        || !state.is_aligned()
        || size != km_pitch_v1_size()
        || data.is_null()
        || !data.is_aligned()
        || count % 2 != 0
        || count > i32::MAX as usize
        || !(-12..=12).contains(&key)
        || key == 0
    {
        return 0;
    }
    std::panic::catch_unwind(|| {
        let engine = &mut *state.cast::<Engine>();
        engine.run(std::slice::from_raw_parts_mut(data, count), key);
        1
    })
    .unwrap_or(0)
}
