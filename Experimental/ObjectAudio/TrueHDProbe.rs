use std::{collections::BTreeMap, error::Error, fmt::Write, io::{self, Read}};
use truehd::{
    process::{decode::{DecodedAccessUnit, Decoder}, extract::Extractor, parse::Parser},
    structs::oamd::ObjectAudioMetadataPayload,
    utils::errors::ExtractError,
};

const INPUT_LIMIT: u64 = 2 * 1024 * 1024;
const UNIT_LIMIT: usize = 4_096;

fn main() -> Result<(), Box<dyn Error>> {
    let mut arguments = std::env::args().skip(1);
    let mut preview = match arguments.next().as_deref() {
        Some("--spatial-fixture") if arguments.next().is_none() => Some(SpatialFixture::default()),
        None => None,
        _ => return Err("Unknown probe option".into()),
    };
    let mut bytes = Vec::new();
    io::stdin().lock().take(INPUT_LIMIT + 1).read_to_end(&mut bytes)?;
    if bytes.is_empty() || bytes.len() as u64 > INPUT_LIMIT {
        return Err("A nonempty TrueHD fixture within the input budget is required".into());
    }

    let mut extractor = Extractor::default();
    extractor.push_bytes(&bytes);
    let mut parser = Parser::default();
    parser.set_check_fifo(false);
    parser.set_required_presentations(&[false, false, false, true]);
    let mut decoder = Decoder::default();

    let mut frames = 0usize;
    let mut lanes = 0usize;
    let mut updates = 0usize;
    let mut positioned_objects = 0usize;
    let mut rate = 0;
    let mut active_lanes = [false; 16];
    let mut pcm_digest = 0xcbf2_9ce4_8422_2325_u64;
    for (index, unit) in extractor.enumerate() {
        if index >= UNIT_LIMIT { return Err("Access unit budget exceeded".into()); }
        let frame = match unit {
            Ok(frame) => frame,
            Err(ExtractError::InsufficientData) => break,
            Err(error) => return Err(error.into()),
        };
        let access = parser.parse(&frame)?;
        let mut presentations = decoder.decode_presentations(&access, &[false, false, false, true])?;
        let sample = presentations[3].take().ok_or("Track has no object presentation")?;
        if sample.is_duplicate { continue; }
        if !matches!(sample.sampling_frequency, 48_000 | 96_000 | 192_000)
            || sample.sample_length > sample.pcm_data.len()
            || !(1..=active_lanes.len()).contains(&sample.channel_count)
            || (lanes > 0 && (lanes != sample.channel_count || rate != sample.sampling_frequency))
            || sample.oamd.len() > 16 {
            return Err("Invalid or changing decoded object format".into());
        }
        if let Some(preview) = &mut preview {
            preview.add_samples(frames, &sample)?;
        }
        for row in &sample.pcm_data[..sample.sample_length] {
            for (i, &value) in row[..sample.channel_count].iter().enumerate() {
                if !(-8_388_608..=8_388_607).contains(&value) { return Err("PCM exceeds 24 bits".into()); }
                active_lanes[i] |= value != 0;
                for byte in value.to_le_bytes() {
                    pcm_digest = (pcm_digest ^ u64::from(byte)).wrapping_mul(0x100_0000_01b3);
                }
            }
        }
        for update in &sample.oamd {
            if !(1..=16).contains(&update.object_count) {
                return Err("Invalid metadata element count".into());
            }
            let positions = update.get_damf_pos();
            for object in positions {
                if !object.iter().flatten().all(|value| value.is_finite()) {
                    return Err("Invalid object position".into());
                }
                if !object.is_empty() { positioned_objects += 1; }
            }
            if let Some(preview) = &mut preview {
                preview.add_positions(frames, sample.channel_count, update)?;
            }
            updates += 1;
        }
        frames += sample.sample_length;
        lanes = sample.channel_count;
        rate = sample.sampling_frequency;
        // Branch bookkeeping otherwise grows over an unbounded stream.
        parser.take_branches();
    }
    if frames == 0 { return Err("No verifiable samples in the immersive presentation".into()); }
    if let Some(preview) = &preview {
        return preview.write(rate);
    }
    println!("Recovered {frames} frames of 24-bit PCM at {rate} Hz in {lanes} lanes, {} active lanes, {updates} metadata updates and {positioned_objects} object position records.",
        active_lanes.iter().filter(|&&active| active).count());
    println!("PCM digest {pcm_digest:016x}");
    Ok(())
}


#[derive(Clone, Copy)]
struct Point {
    position: [f64; 3],
    gain: i8,
    ramp_frames: u16,
}

// Developer fixture bridge for the renderer check. Keeps the speaker bed separate from moving object lanes.
#[derive(Default)]
struct SpatialFixture {
    pcm: [Vec<i32>; 16],
    points: [BTreeMap<usize, Point>; 16],
    bed_labels: Option<Vec<usize>>,
}

impl SpatialFixture {
    const FRAME_LIMIT: usize = 8_192;

    fn add_samples(&mut self, start: usize, frame: &DecodedAccessUnit) -> Result<(), Box<dyn Error>> {
        if start + frame.sample_length > Self::FRAME_LIMIT {
            return Err("Spatial fixture exceeds its frame budget".into());
        }
        for row in &frame.pcm_data[..frame.sample_length] {
            for (channel, &value) in row[..frame.channel_count].iter().enumerate() {
                self.pcm[channel].push(value);
            }
        }
        Ok(())
    }

    fn add_positions(
        &mut self,
        start: usize,
        lanes: usize,
        update: &ObjectAudioMetadataPayload,
    ) -> Result<(), Box<dyn Error>> {
        let Some(element) = update.object_element.as_ref() else { return Ok(()); };
        let assignment = &update.program_assignment;
        let first_object = assignment.num_bed_objects;
        if assignment.num_isf_objects != 0 || first_object >= lanes || update.object_count != lanes
            || element.object_data.len() != lanes {
            return Err("Unsupported or changing object lane layout".into());
        }
        let bed_labels: Vec<_> = assignment.bed_assignment.iter().flat_map(|bed| bed.to_index_vec()).collect();
        if bed_labels.len() != first_object
            || self.bed_labels.as_ref().is_some_and(|previous| *previous != bed_labels)
            || bed_labels.iter().enumerate().any(|(index, label)| bed_labels[..index].contains(label))
        {
            return Err("Unsupported or changing bed layout".into());
        }
        self.bed_labels = Some(bed_labels);
        let positions = update.get_damf_pos();
        let timing = &element.md_update_info;
        for (lane, lane_positions) in positions.iter().enumerate().skip(first_object) {
            if lane_positions.len() != timing.block_update_info.len() {
                return Err("Object position and timing lengths disagree".into());
            }
            for (block, &position) in lane_positions.iter().enumerate() {
                let metadata = &element.object_data[lane][block];
                let update_time = &timing.block_update_info[block];
                let Some(frame) = usize::try_from(update.evo_sample_offset).ok()
                    .and_then(|offset| start.checked_add(offset))
                    .and_then(|base| base.checked_add(timing.sample_offset))
                    .and_then(|base| base.checked_add(32 * usize::from(update_time.block_offset_factor_bits)))
                else { return Err("Invalid object timestamp".into()); };
                if frame > Self::FRAME_LIMIT || self.points[lane].len() >= 256 {
                    return Err("Spatial fixture exceeds its metadata budget".into());
                }
                let gain = if metadata.b_object_not_active { -128 } else { metadata.object_basic_info.object_gain };
                self.points[lane].insert(frame, Point { position, gain, ramp_frames: update_time.ramp_duration });
            }
        }
        Ok(())
    }

    fn write(&self, rate: u32) -> Result<(), Box<dyn Error>> {
        let mut output = format!(r#"{{"rate":{rate},"objects":["#);
        let Some(start) = self.points.iter().filter_map(|points| points.first_key_value().map(|(&frame, _)| frame)).min() else {
            return Err("No object positions were recovered".into());
        };
        let mut count = 0;
        for (samples, points) in self.pcm.iter().zip(&self.points) {
            let Some((&first, _)) = points.first_key_value() else { continue; };
            if first != start { return Err("Object lanes disagree on the first positioned frame".into()); }
            let Some(pcm) = samples.get(start..) else { continue; };
            if pcm.is_empty() || !pcm.iter().any(|&value| value != 0) { continue; }
            // The fixture starts where its first object's pose is known. Production needs synchronized preroll.
            if count > 0 { output.push(','); }
            count += 1;
            write!(&mut output, r#"{{"pcm":{:?},"points":["#, pcm)?;
            for (i, (&frame, point)) in points.range(..samples.len()).enumerate() {
                if i > 0 { output.push(','); }
                let [right, front, up] = point.position;
                write!(&mut output,
                    r#"{{"frame":{},"right":{right},"front":{front},"up":{up},"gainDB":{},"rampFrames":{}}}"#,
                    frame - first, point.gain, point.ramp_frames)?;
            }
            output.push_str("]}");
        }
        output.push(']');
        if let Some(labels) = self.bed_labels.as_ref().filter(|labels| !labels.is_empty()) {
            write!(&mut output, r#","bed":{{"labels":{:?},"pcm":["#, labels)?;
            for (lane, pcm) in self.pcm[..labels.len()].iter().enumerate() {
                if lane > 0 { output.push(','); }
                write!(&mut output, "{:?}", &pcm[start..])?;
            }
            output.push_str("]}");
        }
        output.push('}');
        if count == 0 || output.len() > 1_048_576 {
            return Err("No bounded, audible object with known positions".into());
        }
        println!("{output}");
        Ok(())
    }
}
