use std::{collections::VecDeque, ffi::c_void, panic::{AssertUnwindSafe, catch_unwind}, slice};
use truehd::{
    process::{decode::Decoder, extract::Extractor, parse::Parser},
    utils::errors::ExtractError,
};

const LANES: usize = 16;
const FRAMES: usize = 160;
const EVENTS: usize = 128;
const RATE: i64 = 48_000;
const INPUT_LIMIT: usize = 128 * 1024;
const REQUIRED: [bool; 4] = [false, false, false, true];

#[derive(Copy, Clone, Default)]
#[repr(C)]
pub struct Event {
    frame: u64,
    ramp: u16,
    lane: u8,
    gain: i8,
    right: f32,
    front: f32,
    up: f32,
}

#[repr(C)]
pub struct Block {
    pts: i64,
    start: u64,
    frames: u16,
    lanes: u16,
    bed: u16,
    events: u16,
    speakers: [u8; LANES],
    pcm: [[i32; LANES]; FRAMES],
    poses: [Event; EVENTS],
}

struct Objects {
    input: Extractor,
    parser: Parser,
    decoder: Decoder,
    offsets: VecDeque<(u64, i64)>,
    supplied: u64,
    samples: u64,
    anchor: Option<i64>,
    active: Option<(usize, Vec<u8>)>,
}

impl Objects {
    fn new() -> Self {
        let mut parser = Parser::default();
        parser.set_check_fifo(false);
        parser.set_required_presentations(&REQUIRED);
        Self { input: Extractor::default(), parser, decoder: Decoder::default(), offsets: VecDeque::new(),
               supplied: 0, samples: 0, anchor: None, active: None }
    }

    fn push(&mut self, bytes: &[u8], pts: i64) -> Result<(), ()> {
        let pending = self.supplied.checked_sub(self.input.stream_position()).ok_or(())?;
        if pending + bytes.len() as u64 > INPUT_LIMIT as u64 || self.offsets.len() >= 512
            || !(-60_000_000..=86_400_000_000).contains(&pts)
        { return Err(()); }
        self.offsets.push_back((self.supplied, pts));
        self.supplied = self.supplied.checked_add(bytes.len() as u64).ok_or(())?;
        self.input.push_bytes(bytes);
        Ok(())
    }

    fn pull(&mut self, out: &mut Block) -> Result<i32, i32> {
        let frame = match self.input.next() {
            Some(Ok(frame)) => frame,
            None | Some(Err(ExtractError::InsufficientData)) => return Ok(0),
            Some(Err(_)) => return Err(-10),
        };
        while self.offsets.get(1).is_some_and(|item| item.0 <= frame.offset) {
            self.offsets.pop_front();
        }
        let &(offset, source_time) = self.offsets.front().ok_or(-16)?;
        let access = self.parser.parse(&frame).map_err(|_| -11)?;
        self.parser.take_branches();
        let mut decoded = self.decoder.decode_presentations(&access, &REQUIRED).map_err(|_| -11)?;
        let sample = decoded[3].take().ok_or(-12)?;
        if sample.sampling_frequency != RATE as u32 || sample.sample_length > FRAMES
            || !(1..=LANES).contains(&sample.channel_count)
            || sample.oamd.len() > 16
        { return Err(-16); }

        let start = self.samples;
        self.samples = self.samples.checked_add(sample.sample_length as u64).ok_or(-16)?;
        let sample_time = i64::try_from(start).map_err(|_| -16)? * 1_000_000 / RATE;
        let mut anchor = *self.anchor.get_or_insert(source_time);
        let mut pts = anchor.checked_add(sample_time).ok_or(-16)?;
        if frame.offset == offset && (source_time - pts).abs() > 35_000 {
            // A video seek can first return an isolated audio packet. Re-anchor
            // before the first rendered block, when no listener timeline exists.
            if self.active.is_some() { return Err(-13); }
            anchor = source_time.checked_sub(sample_time).ok_or(-16)?;
            self.anchor = Some(anchor);
            pts = source_time;
        }

        let mut events = 0;
        for metadata in &sample.oamd {
            let Some(element) = metadata.object_element.as_ref() else { continue; };
            let program = &metadata.program_assignment;
            let beds = program.num_bed_objects;
            if program.num_isf_objects != 0 || beds >= sample.channel_count
                || metadata.object_count != sample.channel_count || element.object_data.len() != sample.channel_count
            { return Err(-16); }
            let labels: Vec<u8> = program.bed_assignment.iter().flat_map(|bed| bed.to_index_vec())
                .map(|label| label as u8).collect();
            if labels.len() != beds || labels.iter().enumerate().any(|(i, label)| labels[..i].contains(label)) {
                return Err(-16);
            }
            if self.active.as_ref().is_some_and(|(lanes, old)| *lanes != sample.channel_count || *old != labels) {
                return Err(-16);
            }
            self.active = Some((sample.channel_count, labels));
            let positions = metadata.get_damf_pos();
            let timing = &element.md_update_info;
            for (lane, coordinates) in positions.iter().enumerate().skip(beds) {
                if coordinates.len() != timing.block_update_info.len()
                    || coordinates.len() != element.object_data[lane].len()
                { return Err(-16); }
                for (step, &[right, front, up]) in coordinates.iter().enumerate() {
                    if events >= EVENTS || [right, front, up].iter().any(|n| !(-1.0..=1.0).contains(n)) {
                        return Err(-16);
                    }
                    let object = &element.object_data[lane][step];
                    let time = &timing.block_update_info[step];
                    let offset = metadata.evo_sample_offset.checked_add(timing.sample_offset as u64)
                        .and_then(|value| value.checked_add(32 * u64::from(time.block_offset_factor_bits))).ok_or(-16)?;
                    if offset > 4096 || time.ramp_duration > 2048 { return Err(-16); }
                    out.poses[events] = Event {
                        frame: start.checked_add(offset).ok_or(-16)?,
                        ramp: time.ramp_duration,
                        lane: lane as u8,
                        gain: if object.b_object_not_active { -128 } else { object.object_basic_info.object_gain },
                        right: right as f32,
                        front: front as f32,
                        up: if object.object_render_info.b_enable_elevation { up as f32 } else { 0.0 },
                    };
                    events += 1;
                }
            }
        }

        let Some((lanes, bed)) = &self.active else {
            return if self.samples <= RATE as u64 { Ok(2) } else { Err(-14) };
        };
        if *lanes != sample.channel_count { return Err(-16); }
        out.pts = pts;
        out.start = start;
        out.frames = sample.sample_length as u16;
        out.lanes = *lanes as u16;
        out.bed = bed.len() as u16;
        out.events = events as u16;
        out.speakers[..bed.len()].copy_from_slice(bed);
        for (dst, row) in out.pcm.iter_mut().zip(&sample.pcm_data).take(sample.sample_length) {
            if row[..*lanes].iter().any(|value| !(-8_388_608..=8_388_607).contains(value)) {
                return Err(-16);
            }
            *dst = *row;
        }
        Ok(1)
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn ca_objects_create() -> *mut c_void {
    catch_unwind(|| Box::into_raw(Box::new(Objects::new())).cast()).unwrap_or(std::ptr::null_mut())
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn ca_objects_destroy(decoder: *mut c_void) {
    if !decoder.is_null() { drop(unsafe { Box::from_raw(decoder.cast::<Objects>()) }); }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn ca_objects_push(decoder: *mut c_void, bytes: *const u8, size: usize, pts: i64) -> i32 {
    if decoder.is_null() || bytes.is_null() || !(1..=65_536).contains(&size) { return -1; }
    catch_unwind(AssertUnwindSafe(|| {
        let decoder = unsafe { &mut *decoder.cast::<Objects>() };
        let bytes = unsafe { slice::from_raw_parts(bytes, size) };
        decoder.push(bytes, pts).map_or(-1, |_| 0)
    })).unwrap_or(-1)
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn ca_objects_pull(decoder: *mut c_void, block: *mut Block) -> i32 {
    if decoder.is_null() || block.is_null() { return -1; }
    catch_unwind(AssertUnwindSafe(|| {
        let decoder = unsafe { &mut *decoder.cast::<Objects>() };
        decoder.pull(unsafe { &mut *block }).unwrap_or_else(|error| error)
    })).unwrap_or(-1)
}
