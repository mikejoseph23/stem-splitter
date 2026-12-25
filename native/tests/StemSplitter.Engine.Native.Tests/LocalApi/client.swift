// A stand-in for Play Music Online: a sandboxed app that knows docs/library-format.md and docs/local-api.md and nothing
// else. The test drives it by lines on standard input and reads what it prints.
//   add <resource.wav> <title>   put a song into the shared library -> "added <id>"
//   connect                      find Stem Splitter through .api/endpoint.json, send the preface -> "connected"
//   { ...                        sent as it is; every line that comes back is printed
//   read <id>                    read the finished stems -> "read <ready>/<total> <bytes> <loudest>"
//   delete <id>                  mark the song as deleted -> "deleted"
// "closed" is printed when the connection ends.
import CryptoKit
import Foundation
import Network

setvbuf(stdout, nil, _IOLBF, 0)
let library = URL(fileURLWithPath: CommandLine.arguments[1])
let songs = library.appendingPathComponent("songs")
var connection: NWConnection?
var pending = Data()

func receive(_ from: NWConnection) {
    from.receive(minimumIncompleteLength: 1, maximumLength: 65536) { data, _, ended, error in
        if let data { pending.append(data) }
        while let end = pending.firstIndex(of: 10) {
            print(String(decoding: pending[pending.startIndex..<end], as: UTF8.self))
            pending = Data(pending[(end + 1)...])
        }
        if ended || error != nil { from.cancel(); print("closed") } else { receive(from) }
    }
}

func add(_ name: String, _ title: String) throws {
    let source = Bundle.main.resourceURL!.appendingPathComponent(name)
    let bytes = try Data(contentsOf: source)
    let hash = SHA256.hash(data: bytes).map { String(format: "%02x", $0) }.joined()
    let id = "\(hash.prefix(16))-htdemucs"
    let build = songs.appendingPathComponent(".new-" + UUID().uuidString.lowercased().replacingOccurrences(of: "-", with: "").prefix(12))
    try FileManager.default.createDirectory(at: build, withIntermediateDirectories: true)
    try bytes.write(to: build.appendingPathComponent("source.wav"))
    try Data().write(to: build.appendingPathComponent("used"))
    try Data().write(to: build.appendingPathComponent("keep"))
    let song: [String: Any] = ["version": 1, "title": title, "source": "source.wav", "source_name": name, "added_by": "play-music-online", "created": Int(Date().timeIntervalSince1970)]
    try JSONSerialization.data(withJSONObject: song).write(to: build.appendingPathComponent("song.json"))
    try FileManager.default.moveItem(at: build, to: songs.appendingPathComponent(id))
    print("added \(id)")
}

func connect() throws {
    let endpoint = try JSONSerialization.jsonObject(with: Data(contentsOf: library.appendingPathComponent(".api/endpoint.json"))) as! [String: Any]
    precondition(endpoint["transport"] as? Int == 1)
    let c = NWConnection(host: "127.0.0.1", port: NWEndpoint.Port(rawValue: UInt16(endpoint["port"] as! Int))!, using: .tcp)
    pending = Data()
    connection = c
    c.stateUpdateHandler = { state in
        switch state {
        case .ready: c.send(content: Data("stem-splitter-api 1\n".utf8), completion: .idempotent); print("connected"); receive(c)
        case .waiting(let error), .failed(let error): print("error \(error)")
        default: break
        }
    }
    c.start(queue: .main)
}

func read(_ id: String) throws {
    let folder = songs.appendingPathComponent(id)
    let meta = try JSONSerialization.jsonObject(with: Data(contentsOf: folder.appendingPathComponent("meta.json"))) as! [String: Any]
    let ready = meta["chunks_ready"] as! [Bool]
    let stems = try Data(contentsOf: folder.appendingPathComponent("stems.i16"))
    let loudest = stems.withUnsafeBytes { $0.bindMemory(to: Int16.self).reduce(0) { max($0, abs(Int($1))) } }
    print("read \(ready.filter { $0 }.count)/\(ready.count) \(stems.count) \(loudest)")
}

DispatchQueue.global().async {
    while let line = readLine() {
        DispatchQueue.main.sync {
            let words = line.split(separator: " ", maxSplits: 2).map(String.init)
            do {
                switch words[0] {
                case "add": try add(words[1], words[2])
                case "connect": try connect()
                case "read": try read(words[1])
                case "delete": try Data().write(to: songs.appendingPathComponent(words[1]).appendingPathComponent("deleted")); print("deleted")
                default: connection?.send(content: Data((line + "\n").utf8), completion: .idempotent)
                }
            } catch { print("error \(error)") }
        }
    }
    exit(0)
}
dispatchMain()
