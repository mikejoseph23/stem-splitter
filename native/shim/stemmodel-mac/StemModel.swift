// libstemmodel: a small C ABI over Core ML for the htdemucs network (STFT outside the graph).
//
// The production form of the engine spike's route 3 (native/spikes/engine/coreml-shim/StemCoreML.swift). Called from
// C# by StemSplitter.Engine.Native (CoreMLInterop.cs) with P/Invoke. Build: native/shim/stemmodel-mac/build.sh.
//
// Model contract (docs/native-engine-spike.md, "Model tensors"): inputs mix [1, 2, seg] and spec [1, 4, bins, frames];
// outputs spec_out [1, S, 4, bins, frames] and wave_out [1, S, 2, seg]; every tensor float32 in C order.
//
// Every function that can fail writes one readable sentence into err (NUL-terminated, at most errLen bytes) and
// returns non-zero (or nil). One prediction at a time per handle; the caller serializes.

import CoreML
import Accelerate
import Foundation

/// Bumped whenever a signature below changes, so the C# side can refuse a stale library with a clear message.
private let abiVersion: Int32 = 3

private final class Engine {
    let model: MLModel
    let sources: Int
    let seg: Int
    let bins: Int
    let frames: Int

    init(model: MLModel, sources: Int, seg: Int, bins: Int, frames: Int) {
        self.model = model
        self.sources = sources
        self.seg = seg
        self.bins = bins
        self.frames = frames
    }
}

private func fail(_ message: String, _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) {
    guard let err, errLen > 0 else { return }
    let bytes = Array(message.utf8.prefix(Int(errLen) - 1))
    for (i, b) in bytes.enumerated() { err[i] = CChar(bitPattern: b) }
    err[bytes.count] = 0
}

@_cdecl("scm_abi_version")
public func scm_abi_version() -> Int32 { abiVersion }

/// Compiles an .mlpackage into an .mlmodelc folder at dst (replaced if present). The caller compiles into a temporary
/// name and renames it, so a half-written dst is never mistaken for a finished one.
@_cdecl("scm_compile")
public func scm_compile(_ src: UnsafePointer<CChar>, _ dst: UnsafePointer<CChar>,
                        _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) -> Int32 {
    autoreleasepool {
        do {
            let tmp = try MLModel.compileModel(at: URL(fileURLWithPath: String(cString: src)))
            let target = URL(fileURLWithPath: String(cString: dst))
            let fm = FileManager.default
            if fm.fileExists(atPath: target.path) { try fm.removeItem(at: target) }
            try fm.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
            try fm.moveItem(at: tmp, to: target)
            return 0
        } catch {
            fail("Core ML could not compile the model: \(error.localizedDescription)", err, errLen)
            return 1
        }
    }
}

private func shapeOf(_ d: MLFeatureDescription?) -> [Int]? {
    guard let c = d?.multiArrayConstraint, c.dataType == .float32 else { return nil }
    return c.shape.map { $0.intValue }
}

/// Loads a compiled model. units: 0 CPU only, 1 CPU and GPU, 2 all (includes the Neural Engine), 3 CPU and Neural
/// Engine. Checks the model's inputs and outputs against the expected shapes, so a wrong file fails here with a
/// readable reason instead of on the first window.
@_cdecl("scm_load")
public func scm_load(_ path: UnsafePointer<CChar>, _ units: Int32, _ sources: Int32, _ seg: Int32, _ bins: Int32,
                     _ frames: Int32, _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) -> UnsafeMutableRawPointer? {
    autoreleasepool {
        let config = MLModelConfiguration()
        switch units {
        case 0: config.computeUnits = .cpuOnly
        case 2: config.computeUnits = .all
        case 3: config.computeUnits = .cpuAndNeuralEngine
        default: config.computeUnits = .cpuAndGPU
        }
        let model: MLModel
        do {
            model = try MLModel(contentsOf: URL(fileURLWithPath: String(cString: path)), configuration: config)
        } catch {
            fail("Core ML could not load the model: \(error.localizedDescription)", err, errLen)
            return nil
        }
        let s = Int(sources), n = Int(seg), b = Int(bins), t = Int(frames)
        let desc = model.modelDescription
        let expected: [(String, [Int], Bool)] = [
            ("mix", [1, 2, n], true), ("spec", [1, 4, b, t], true),
            ("spec_out", [1, s, 4, b, t], false), ("wave_out", [1, s, 2, n], false),
        ]
        for (name, shape, isInput) in expected {
            let d = isInput ? desc.inputDescriptionsByName[name] : desc.outputDescriptionsByName[name]
            guard let actual = shapeOf(d) else {
                fail("The model has no float32 \(isInput ? "input" : "output") named \(name); it is not an htdemucs network export.", err, errLen)
                return nil
            }
            if actual != shape {
                fail("The model's \(name) has shape \(actual), expected \(shape).", err, errLen)
                return nil
            }
        }
        let engine = Engine(model: model, sources: s, seg: n, bins: b, frames: t)
        return Unmanaged.passRetained(engine).toOpaque()
    }
}

@_cdecl("scm_free")
public func scm_free(_ handle: UnsafeMutableRawPointer?) {
    guard let handle else { return }
    Unmanaged<Engine>.fromOpaque(handle).release()
}

/// Copies a float32 MLMultiArray of the expected shape into dst, honouring its strides.
private func copyOut(_ a: MLMultiArray, _ dst: UnsafeMutablePointer<Float>, _ shape: [Int]) -> Bool {
    guard a.dataType == .float32, a.shape.map({ $0.intValue }) == shape else { return false }
    let strides = a.strides.map { $0.intValue }
    var contiguous = true
    var expect = 1
    for d in stride(from: shape.count - 1, through: 0, by: -1) {
        if shape[d] > 1 && strides[d] != expect { contiguous = false }
        expect *= shape[d]
    }
    let count = shape.reduce(1, *)
    a.withUnsafeBufferPointer(ofType: Float.self) { src in
        if contiguous {
            dst.update(from: src.baseAddress!, count: count)
            return
        }
        // General strided copy; the last axis is walked in a tight loop.
        let rank = shape.count
        var idx = [Int](repeating: 0, count: rank)
        let inner = shape[rank - 1], innerStride = strides[rank - 1]
        var out = 0
        while out < count {
            var base = 0
            for d in 0..<(rank - 1) { base += idx[d] * strides[d] }
            for i in 0..<inner { dst[out + i] = src[base + i * innerStride] }
            out += inner
            var d = rank - 2
            while d >= 0 {
                idx[d] += 1
                if idx[d] < shape[d] { break }
                idx[d] = 0
                d -= 1
            }
        }
    }
    return true
}

/// One window. mix [1, 2, seg] and spec [1, 4, bins, frames] in (read in place, not copied); specOut
/// [1, S, 4, bins, frames] and waveOut [1, S, 2, seg] out. The whole call runs in its own autorelease pool: .NET
/// threads have none, and Core ML's output arrays are autoreleased.
@_cdecl("scm_predict")
public func scm_predict(_ handle: UnsafeMutableRawPointer,
                        _ mix: UnsafeMutablePointer<Float>, _ spec: UnsafeMutablePointer<Float>,
                        _ specOut: UnsafeMutablePointer<Float>, _ waveOut: UnsafeMutablePointer<Float>,
                        _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) -> Int32 {
    let e = Unmanaged<Engine>.fromOpaque(handle).takeUnretainedValue()
    return autoreleasepool {
        do {
            let mixArr = try MLMultiArray(dataPointer: mix, shape: [1, 2, e.seg as NSNumber], dataType: .float32,
                                          strides: [2 * e.seg as NSNumber, e.seg as NSNumber, 1])
            let specArr = try MLMultiArray(dataPointer: spec, shape: [1, 4, e.bins as NSNumber, e.frames as NSNumber],
                                           dataType: .float32,
                                           strides: [4 * e.bins * e.frames as NSNumber, e.bins * e.frames as NSNumber,
                                                     e.frames as NSNumber, 1])
            let input = try MLDictionaryFeatureProvider(dictionary: [
                "mix": MLFeatureValue(multiArray: mixArr),
                "spec": MLFeatureValue(multiArray: specArr),
            ])
            let result = try e.model.prediction(from: input)
            guard let so = result.featureValue(for: "spec_out")?.multiArrayValue,
                  let wo = result.featureValue(for: "wave_out")?.multiArrayValue else {
                fail("The model has no spec_out or wave_out output.", err, errLen)
                return 2
            }
            guard copyOut(so, specOut, [1, e.sources, 4, e.bins, e.frames]),
                  copyOut(wo, waveOut, [1, e.sources, 2, e.seg]) else {
                fail("The model's outputs have an unexpected shape or type.", err, errLen)
                return 3
            }
            return 0
        } catch {
            fail("Core ML prediction failed: \(error.localizedDescription)", err, errLen)
            return 1
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------
// HTDemucs' spectrogram and its inverse on Accelerate (vDSP double-precision DFT), the same arithmetic as the
// portable managed DemucsSpectral in StemSplitter.Core/Dsp (see its comments for the demucs details) with the loops
// in optimized native code. Layouts: mix and wave planar float32 [S or 1, 2, seg]; spec [4, bins, frames] with
// channel 2c the real and 2c + 1 the imaginary part of audio channel c; specOut [S, 4, bins, frames].
// One call at a time per handle (it keeps its overlap-add buffers between calls).
// ---------------------------------------------------------------------------------------------------------------

private final class Spectral {
    let seg: Int, nfft: Int, hop: Int, bins: Int, frames: Int, pad: Int
    let block = 16                     // frames per parallel task; at least 3 (see the overlap-add combine)
    let blocks: Int, blockLength: Int
    let window: [Double]
    let padIndex: [Int32]
    let invEnvelope: [Float]
    private var ola: UnsafeMutablePointer<Double>?
    private var olaCount = 0

    deinit { ola?.deallocate() }

    init(seg: Int, nfft: Int) {
        let hop = nfft / 4, frames = (seg + hop - 1) / hop, pad = hop / 2 * 3
        let padded = frames * hop + 2 * pad
        let centered = padded + nfft
        let allFrames = frames + 4
        let window = (0..<nfft).map { 0.5 - 0.5 * cos(2 * Double.pi * Double($0) / Double(nfft)) }
        func reflect(_ i: Int, _ n: Int) -> Int { i < 0 ? -i : (i >= n ? 2 * (n - 1) - i : i) }
        var envelope = [Double](repeating: 0, count: (allFrames - 1) * hop + nfft)
        for t in 0..<allFrames { for n in 0..<nfft { envelope[t * hop + n] += window[n] * window[n] } }
        let offset = nfft / 2 + pad
        self.seg = seg
        self.nfft = nfft
        self.hop = hop
        self.bins = nfft / 2
        self.frames = frames
        self.pad = pad
        self.window = window
        self.padIndex = (0..<centered).map { Int32(reflect(reflect($0 - nfft / 2, padded) - pad, seg)) }
        self.invEnvelope = (0..<seg).map { Float(1.0 / max(envelope[offset + $0], 1e-11)) }
        self.blocks = (frames + 16 - 1) / 16
        self.blockLength = (16 - 1) * hop + nfft
    }

    var specLength: Int { 4 * bins * frames }

    func spec(_ mix: UnsafePointer<Float>, _ out: UnsafeMutablePointer<Float>) {
        let scale = 1.0 / Double(nfft).squareRoot()
        let (seg, nfft, hop, bins, frames, block) = (self.seg, self.nfft, self.hop, self.bins, self.frames, self.block)
        window.withUnsafeBufferPointer { win in
        padIndex.withUnsafeBufferPointer { idx in
            DispatchQueue.concurrentPerform(iterations: blocks) { b in
                guard let setup = vDSP_DFT_zop_CreateSetupD(nil, vDSP_Length(nfft), .FORWARD) else { return }
                defer { vDSP_DFT_DestroySetupD(setup) }
                var ir = [Double](repeating: 0, count: nfft), ii = ir, orr = ir, oi = ir
                for f in (b * block)..<min(frames, (b + 1) * block) {
                    let at = (f + 2) * hop
                    for n in 0..<nfft {
                        let src = Int(idx[at + n])
                        ir[n] = win[n] * Double(mix[src])
                        ii[n] = win[n] * Double(mix[seg + src])
                    }
                    vDSP_DFT_ExecuteD(setup, ir, ii, &orr, &oi)
                    for k in 0..<bins {
                        let nk = (nfft - k) & (nfft - 1)
                        let lr = 0.5 * (orr[k] + orr[nk]), li = 0.5 * (oi[k] - oi[nk])
                        let rr = 0.5 * (oi[k] + oi[nk]), ri = -0.5 * (orr[k] - orr[nk])
                        out[(0 * bins + k) * frames + f] = Float(lr * scale)
                        out[(1 * bins + k) * frames + f] = Float(li * scale)
                        out[(2 * bins + k) * frames + f] = Float(rr * scale)
                        out[(3 * bins + k) * frames + f] = Float(ri * scale)
                    }
                }
            }
        }
        }
    }

    func ispec(_ specOut: UnsafePointer<Float>, _ sources: Int, _ add: UnsafePointer<Float>?, _ wave: UnsafeMutablePointer<Float>) {
        let (seg, nfft, hop, bins, frames, block, blocks, blockLength) =
            (self.seg, self.nfft, self.hop, self.bins, self.frames, self.block, self.blocks, self.blockLength)
        let specLength = self.specLength
        let scale = Double(nfft).squareRoot() / Double(nfft)
        // One overlap-add buffer per (source, block of frames), so no two tasks write the same memory.
        let need = sources * blocks * 2 * blockLength
        if olaCount < need {
            ola?.deallocate()
            ola = UnsafeMutablePointer<Double>.allocate(capacity: need)
            olaCount = need
        }
        let base = ola!
        let bufs = (0..<(sources * blocks)).map { base + $0 * 2 * blockLength }
        window.withUnsafeBufferPointer { win in
            DispatchQueue.concurrentPerform(iterations: sources * blocks) { task in
                let s = task / blocks, b = task % blocks
                let src = specOut + s * specLength
                let buf = bufs[task]
                buf.update(repeating: 0, count: 2 * blockLength)
                guard let setup = vDSP_DFT_zop_CreateSetupD(nil, vDSP_Length(nfft), .INVERSE) else { return }
                defer { vDSP_DFT_DestroySetupD(setup) }
                var ir = [Double](repeating: 0, count: nfft), ii = ir, orr = ir, oi = ir
                let f0 = b * block
                for f in f0..<min(frames, f0 + block) {
                    for k in 0..<nfft { ir[k] = 0; ii[k] = 0 }
                    for k in 0..<bins {
                        let lr = Double(src[(0 * bins + k) * frames + f])
                        var li = Double(src[(1 * bins + k) * frames + f])
                        let rr = Double(src[(2 * bins + k) * frames + f])
                        var ri = Double(src[(3 * bins + k) * frames + f])
                        if k == 0 { li = 0; ri = 0 }  // the inverse real FFT ignores the imaginary part of DC
                        ir[k] = lr - ri; ii[k] = li + rr
                        if k > 0 { ir[nfft - k] = lr + ri; ii[nfft - k] = -li + rr }
                    }
                    vDSP_DFT_ExecuteD(setup, ir, ii, &orr, &oi)
                    let at = (f - f0) * hop
                    for n in 0..<nfft {
                        let w = win[n] * scale
                        buf[at + n] += orr[n] * w
                        buf[blockLength + at + n] += oi[n] * w
                    }
                }
            }
        }
        let offset = nfft / 2 + pad, own = block * hop
        invEnvelope.withUnsafeBufferPointer { env in
            DispatchQueue.concurrentPerform(iterations: sources * blocks) { task in
                let s = task / blocks, b = task % blocks
                let start = (b * block + 2) * hop
                let end = b == blocks - 1 ? start + blockLength : start + own
                let j0 = max(0, start - offset), j1 = min(seg, end - offset)
                if j0 >= j1 { return }
                let cur = bufs[task]
                let prev: UnsafeMutablePointer<Double>? = b > 0 ? bufs[task - 1] : nil
                let prevStart = start - own
                for c in 0..<2 {
                    let row = wave + (s * 2 + c) * seg
                    let addRow = add.map { $0 + (s * 2 + c) * seg }
                    let ci = c * blockLength
                    for j in j0..<j1 {
                        let g = offset + j
                        var v = cur[ci + g - start]
                        if let prev, g - prevStart < blockLength { v += prev[ci + g - prevStart] }
                        let x = Float(v) * env[j]
                        row[j] = addRow.map { $0[j] + x } ?? x
                    }
                }
            }
        }
    }
}

/// A spectral handle for windows of seg samples (at least nfft; nfft a power of two). Nil if the sizes are wrong.
@_cdecl("scm_spectral_create")
public func scm_spectral_create(_ seg: Int32, _ nfft: Int32) -> UnsafeMutableRawPointer? {
    guard nfft >= 8, nfft & (nfft - 1) == 0, seg >= nfft else { return nil }
    return Unmanaged.passRetained(Spectral(seg: Int(seg), nfft: Int(nfft))).toOpaque()
}

@_cdecl("scm_spectral_free")
public func scm_spectral_free(_ handle: UnsafeMutableRawPointer?) {
    guard let handle else { return }
    Unmanaged<Spectral>.fromOpaque(handle).release()
}

/// _spec then _magnitude: mix planar [2, seg] to spec [4, bins, frames].
@_cdecl("scm_spec")
public func scm_spec(_ handle: UnsafeMutableRawPointer, _ mix: UnsafePointer<Float>, _ spec: UnsafeMutablePointer<Float>) {
    Unmanaged<Spectral>.fromOpaque(handle).takeUnretainedValue().spec(mix, spec)
}

/// _mask then _ispec for every source: specOut [S, 4, bins, frames] to wave planar [S, 2, seg]. When add is not
/// null, wave = add + iSTFT (the network's time branch plus the spectral branch, in one pass).
@_cdecl("scm_ispec")
public func scm_ispec(_ handle: UnsafeMutableRawPointer, _ specOut: UnsafePointer<Float>, _ sources: Int32,
                      _ add: UnsafePointer<Float>?, _ wave: UnsafeMutablePointer<Float>) {
    Unmanaged<Spectral>.fromOpaque(handle).takeUnretainedValue().ispec(specOut, Int(sources), add, wave)
}
