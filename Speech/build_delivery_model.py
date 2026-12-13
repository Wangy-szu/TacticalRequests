"""Build the Tactical Requests Kokoro delivery graph from its pinned ONNX export."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import struct
import tempfile


PITCH = "/F0_proj/Conv_output_0"
DURATION = "/Div_output_0"
ROUNDED = "/Round_output_0"
CONTROLS = {PITCH: "acting_pitch", DURATION: "acting_timing"}
# Exact producers in the pinned csukuangfj export, including its quantized F0 bias.
PRODUCERS = {
    PITCH: ("/F0_proj/Conv_output_0_bias_add", "Add"),
    DURATION: ("/Div", "Div"),
    ROUNDED: ("/Round", "Round"),
}


def read_varint(data, pos):
    value = 0
    for shift in range(0, 70, 7):
        byte = data[pos]
        pos += 1
        value |= (byte & 127) << shift
        if byte < 128:
            return value, pos
    raise ValueError("Invalid protobuf varint")


def fields(data):
    """Yield protobuf fields and their original wire bytes without copying tensor data."""
    pos = 0
    while pos < len(data):
        start = pos
        tag, pos = read_varint(data, pos)
        wire = tag & 7
        if wire == 0:
            value, pos = read_varint(data, pos)
        else:
            if wire == 2:
                size, pos = read_varint(data, pos)
            elif wire in (1, 5):
                size = 8 if wire == 1 else 4
            else:
                raise ValueError(f"Unexpected protobuf wire type {wire}")
            value = data[pos:pos + size]
            if len(value) != size:
                raise ValueError("Truncated protobuf field")
            pos += size
        yield tag >> 3, value, data[start:pos]


def varint(value):
    encoded = bytearray()
    while value > 127:
        encoded.append((value & 127) | 128)
        value >>= 7
    encoded.append(value)
    return bytes(encoded)


def message(field, payload):
    if isinstance(payload, str):
        payload = payload.encode("utf-8")
    return b"".join((varint(field * 8 + 2), varint(len(payload)), payload))


def integer(field, value):
    return varint(field * 8) + varint(value)


def tensor_info(name, dimensions, element=1):
    # ValueInfoProto -> TypeProto.tensor_type -> TensorShapeProto.
    shape = bytearray()
    for dimension in dimensions:
        item = integer(1, dimension) if isinstance(dimension, int) else message(2, dimension)
        shape.extend(message(1, item))
    tensor = integer(1, element) + message(2, shape)
    return message(1, name) + message(2, message(1, tensor))


def acting_contour(records):
    """Create the audition's semitone curve from the actual token durations in this run."""
    prefix = "tactical_delivery/"

    def constant(name, value, fmt, vector=False):
        target = prefix + name
        tensor = integer(1, 1) if vector else b""
        tensor += integer(2, 7 if fmt == "q" else 1)  # INT64 or FLOAT
        tensor += message(8, target) + message(9, struct.pack("<" + fmt, value))
        records.append(message(5, tensor))
        return target

    def op(name, kind, *inputs, **int_attributes):
        output = prefix + name
        node = b"".join(message(1, item) for item in inputs)
        node += message(2, output) + message(3, output) + message(4, kind)
        for key, value in int_attributes.items():
            attr = message(1, key) + integer(3, value) + integer(20, 2)  # AttributeProto.INT
            node += message(5, attr)
        records.append(message(1, node))
        return output

    idx0 = constant("index0", 0, "q")
    idx1 = constant("index1", 1, "q")
    idx2 = constant("index2", 2, "q")
    axis1 = constant("axis1", 1, "q", vector=True)
    axis0 = constant("axis0", 0, "q", vector=True)
    zero = constant("zero", 0, "f")
    one = constant("one", 1, "f")
    two = constant("two", 2, "f")
    half = constant("half", .5, "f")
    zero_vector = constant("zero_vector", 0, "f", vector=True)

    # Convert token boundaries into F0-frame offsets. Clip is the upstream
    # duration clamp, and F0.1 upsamples each aligned frame exactly twice.
    durations = op("durations", "Squeeze", "/Clip_output_0", axis0)
    ends = op("duration_prefix", "CumSum", durations, idx0)
    boundaries = op("boundaries", "Concat", zero_vector, ends, axis=0)
    frame_offsets = op("frame_offsets", "Mul", boundaries, two)
    spans = op("spans", "Gather", frame_offsets, "acting_spans")
    start = op("starts", "Gather", spans, idx0)
    end = op("ends", "Gather", spans, idx1)
    width = op("width", "Sub", end, start)
    safe_width = op("safe_width", "Max", width, one)

    # Each row is a frame center and each column is a beat. Zero-width
    # or inactive beats contribute zero, including all ordinary readings.
    pitch_shape = op("pitch_shape", "Shape", PITCH + "_before_acting")
    count = op("frame_count", "Gather", pitch_shape, idx2)
    frame_indices = op("frame_indices", "Range", idx0, count, idx1)
    frames = op("frames", "Cast", frame_indices, to=1)
    centers = op("centers", "Add", frames, half)
    column = op("centers_column", "Unsqueeze", centers, axis1)
    elapsed = op("elapsed", "Sub", column, start)
    phase = op("phase", "Div", elapsed, safe_width)
    after = op("after_start", "Greater", elapsed, zero)
    before = op("before_end", "Less", column, end)
    active = op("active", "And", after, before)
    bounded_phase = op("bounded_phase", "Clip", phase, zero, one)
    angle = op("angle", "Mul", bounded_phase, constant("pi", 3.141592653589793, "f"))
    sine = op("sine", "Sin", angle)
    nonnegative_sine = op("nonnegative_sine", "Max", sine, zero)
    taper = op("taper", "Pow", nonnegative_sine, constant("taper_power", .9, "f"))
    semitones = op("semitones", "Gather", "acting_curve", idx0)
    tilt = op("tilt", "Gather", "acting_curve", idx1)
    twice_phase = op("twice_phase", "Mul", bounded_phase, two)
    centered_phase = op("centered_phase", "Sub", twice_phase, one)
    tilted = op("tilted", "Mul", centered_phase, tilt)
    height = op("height", "Add", semitones, tilted)
    shaped = op("shaped", "Mul", taper, height)
    masked = op("masked", "Where", active, shaped, zero)
    total = op("total_semitones", "ReduceSum", masked, axis1, keepdims=0)
    octaves = op("octaves", "Div", total, constant("semitones_per_octave", 12, "f"))
    curve = op("pitch_curve", "Pow", two, octaves)
    return op("combined_pitch", "Mul", "acting_pitch", curve)


def patch_graph(graph):
    records = []
    found = set()
    for field, value, raw in fields(graph):
        if field != 1:  # GraphProto.node
            records.append(raw)
            continue
        node = list(fields(value))
        target = None
        for key, output, _ in node:
            if key == 2:
                name = bytes(output).decode("utf-8")
                if name in PRODUCERS:
                    if target is not None or name in found:
                        raise ValueError(f"Ambiguous producer for {name}")
                    target = name
        if target is not None:
            identities = {key: bytes(v).decode("utf-8") for key, v, _ in node if key in (3, 4)}
            if (identities.get(3), identities.get(4)) != PRODUCERS[target]:
                raise ValueError(f"Unexpected ONNX producer for {target}: {identities}")
            found.add(target)
        if target not in CONTROLS:
            records.append(raw)
            continue
        # Rename only the producer's output. A Mul feeds its original consumers.
        before = target + "_before_acting"
        control = CONTROLS[target]
        target_bytes = target.encode("utf-8")
        records.append(message(1, b"".join(
            message(2, before) if key == 2 and v == target_bytes else part
            for key, v, part in node
        )))
        if target == PITCH:
            control = acting_contour(records)
        # Keep the original audition node names at the two intervention points.
        mul = (message(1, before) + message(1, control) + message(2, target)
               + message(3, "audition_" + CONTROLS[target]) + message(4, "Mul"))
        records.append(message(1, mul))
    if found != PRODUCERS.keys():
        raise ValueError(f"Missing expected ONNX producers: {set(PRODUCERS) - found}")
    records.append(message(11, tensor_info("acting_pitch", ["acting_frames"])))
    records.append(message(11, tensor_info("acting_timing", ["acting_phones"])))
    records.append(message(11, tensor_info("acting_spans", [2, "beats"], element=7)))
    records.append(message(11, tensor_info("acting_curve", [2, "beats"])))
    records.append(message(12, tensor_info(PITCH + "_before_acting", [1, 1, "frames"])))
    records.append(message(12, tensor_info(ROUNDED, [1, "phones"])))
    return b"".join(records)


def build(source, destination):
    manifest = json.loads(Path(__file__).with_name("Kokoro-sources.json").read_text(encoding="utf-8-sig"))
    if source.resolve() == destination.resolve() or (destination.exists() and source.samefile(destination)):
        raise ValueError("The upstream model must be kept separate from the output")
    upstream = memoryview(source.read_bytes())
    if hashlib.sha256(upstream).hexdigest() != manifest["conversion"]["filesSha256"]["model.int8.onnx"]:
        raise ValueError("Upstream ONNX file does not match its pinned SHA-256")
    model = list(fields(upstream))
    if sum(key == 7 for key, _, _ in model) != 1:
        raise ValueError("Expected exactly one main ONNX graph")
    output = b"".join(message(7, patch_graph(value)) if key == 7 else raw for key, value, raw in model)
    digest = hashlib.sha256(output).hexdigest()
    if digest != manifest["deliveryModel"]["sha256"]:
        raise ValueError(f"Generated model does not match the delivery SHA-256: {digest}")

    # A failed or concurrent build must not leave a partial model in the pack.
    temp = tempfile.NamedTemporaryFile(dir=destination.parent, delete=False)
    temporary_path = Path(temp.name)
    try:
        with temp:
            temp.write(output)
        os.replace(temporary_path, destination)
    finally:
        temporary_path.unlink(missing_ok=True)
    print(f"Verified Kokoro delivery model SHA-256 {digest}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    build(args.source, args.destination)
