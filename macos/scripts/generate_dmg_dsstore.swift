import CoreServices
import Darwin
import Foundation

// MARK: - Big-Endian Data Helpers

private extension Data {
    mutating func appendBE(_ value: UInt16) {
        var be = value.bigEndian
        Swift.withUnsafeBytes(of: &be) { append(contentsOf: $0) }
    }

    mutating func appendBE(_ value: Int16) {
        var be = value.bigEndian
        Swift.withUnsafeBytes(of: &be) { append(contentsOf: $0) }
    }

    mutating func appendBE(_ value: UInt32) {
        var be = value.bigEndian
        Swift.withUnsafeBytes(of: &be) { append(contentsOf: $0) }
    }

    mutating func replaceBE(_ value: UInt16, at offset: Int) {
        var be = value.bigEndian
        Swift.withUnsafeBytes(of: &be) {
            replaceSubrange(offset..<(offset + 2), with: $0)
        }
    }

    mutating func appendFixedPascalString(_ string: String, totalBytes: Int) {
        let maxContent = totalBytes - 1
        var utf8 = Array(string.utf8)
        if utf8.count > maxContent {
            utf8 = Array(utf8.prefix(maxContent))
        }
        append(UInt8(utf8.count))
        append(contentsOf: utf8)
        let pad = totalBytes - 1 - utf8.count
        if pad > 0 {
            append(contentsOf: [UInt8](repeating: 0, count: pad))
        }
    }

    mutating func appendUTF16BE(_ string: String) {
        for unit in string.utf16 {
            appendBE(unit)
        }
    }
}

private func macHFSEpochTimestamp(unixSeconds: Int64) -> UInt32 {
    let adjusted = unixSeconds + 2_082_844_800
    if adjusted <= 0 { return 0 }
    if adjusted >= Int64(UInt32.max) { return UInt32.max }
    return UInt32(adjusted)
}

// MARK: - Carbon AliasRecord v2

private func buildAliasRecordV2(
    mountPoint: String,
    volName: String,
    volMacDate: UInt32,
    folderName: String,
    folderCNID: UInt32,
    targetName: String,
    targetCNID: UInt32,
    fileMacDate: UInt32
) -> Data {
    var data = Data()
    data.reserveCapacity(512)

    // 150-byte fixed big-endian header
    data.appendBE(UInt32(0))                               // 0..3   userType
    data.appendBE(UInt16(0))                               // 4..5   totalRecordLength (patched below)
    data.appendBE(UInt16(2))                               // 6..7   version = 2
    data.appendBE(UInt16(0))                               // 8..9   kind = 0 (file)
    data.appendFixedPascalString(volName, totalBytes: 28)  // 10..37 volumeName (Pascal, 28 bytes)
    data.appendBE(volMacDate)                              // 38..41 volumeCreationDate
    data.append(contentsOf: [0x48, 0x2B])                  // 42..43 fsType "H+"
    data.appendBE(UInt16(5))                               // 44..45 diskType (ejectable)
    data.appendBE(folderCNID)                              // 46..49 parentDirCNID
    data.appendFixedPascalString(targetName, totalBytes: 64) // 50..113 fileName (Pascal, 64 bytes)
    data.appendBE(targetCNID)                              // 114..117 fileCNID
    data.appendBE(fileMacDate)                             // 118..121 fileCreationDate
    data.append(contentsOf: [UInt8](repeating: 0, count: 8)) // 122..129 fileType + creator
    data.appendBE(Int16(-1))                               // 130..131 nlvlFrom (-1 = Finder style)
    data.appendBE(Int16(-1))                               // 132..133 nlvlTo (-1 = Finder style)
    data.appendBE(UInt32(0x0000_0D02))                     // 134..137 volAttrs
    data.appendBE(UInt16(0))                               // 138..139 volFSID
    data.append(contentsOf: [UInt8](repeating: 0, count: 10)) // 140..149 reserved

    precondition(data.count == 150, "Carbon AliasRecord v2 header must be exactly 150 bytes")

    func appendTLV(tag: Int16, payload: Data) {
        data.appendBE(tag)
        data.appendBE(UInt16(payload.count))
        data.append(payload)
        if payload.count % 2 == 1 {
            data.append(0)
        }
    }

    // Tag 0: Folder name UTF-8
    appendTLV(tag: 0, payload: Data(folderName.utf8))

    // Tag 16 & 17: HFS+ UTCDateTime for volume creation and file creation
    var volUTC = Data()
    volUTC.appendBE(UInt16(0))
    volUTC.appendBE(volMacDate)
    volUTC.appendBE(UInt16(0))
    appendTLV(tag: 16, payload: volUTC)

    var fileUTC = Data()
    fileUTC.appendBE(UInt16(0))
    fileUTC.appendBE(fileMacDate)
    fileUTC.appendBE(UInt16(0))
    appendTLV(tag: 17, payload: fileUTC)

    // Tag 1: Parent CNID (4 bytes)
    var cnidData = Data()
    cnidData.appendBE(folderCNID)
    appendTLV(tag: 1, payload: cnidData)

    // Tag 2: HFS Carbon path
    appendTLV(tag: 2, payload: Data("\(volName):\(folderName):\(targetName)".utf8))

    // Tag 14: Unicode filename (UInt16 char count + UTF-16BE)
    var targetUTF16 = Data()
    targetUTF16.appendBE(UInt16(targetName.utf16.count))
    targetUTF16.appendUTF16BE(targetName)
    appendTLV(tag: 14, payload: targetUTF16)

    // Tag 15: Unicode volume name (UInt16 char count + UTF-16BE)
    var volUTF16 = Data()
    volUTF16.appendBE(UInt16(volName.utf16.count))
    volUTF16.appendUTF16BE(volName)
    appendTLV(tag: 15, payload: volUTF16)

    // Tag 18: Volume-relative POSIX path
    appendTLV(tag: 18, payload: Data("/\(folderName)/\(targetName)".utf8))

    // Tag 19: Volume mountpoint POSIX path
    appendTLV(tag: 19, payload: Data(mountPoint.utf8))

    // End marker
    data.appendBE(Int16(-1))
    data.appendBE(UInt16(0))

    precondition(data.count <= Int(UInt16.max), "AliasRecord exceeds UInt16 size")
    data.replaceBE(UInt16(data.count), at: 4)
    return data
}

// MARK: - .DS_Store Record Types

private enum DSValue {
    case long(UInt32)
    case type(String) // 4 ASCII chars
    case blob(Data)

    var typeCode: String {
        switch self {
        case .long: return "long"
        case .type: return "type"
        case .blob: return "blob"
        }
    }

    func appendPayload(to data: inout Data) {
        switch self {
        case .long(let v):
            data.appendBE(v)
        case .type(let fourCC):
            let bytes = Array(fourCC.utf8)
            precondition(bytes.count == 4, "FourCC type must be 4 ASCII bytes: \(fourCC)")
            data.append(contentsOf: bytes)
        case .blob(let payload):
            data.appendBE(UInt32(payload.count))
            data.append(payload)
        }
    }
}

private struct DSRecord {
    let filename: String
    let code: String
    let value: DSValue

    static func iloc(filename: String, x: UInt32, y: UInt32) -> DSRecord {
        var ilocData = Data()
        ilocData.reserveCapacity(16)
        ilocData.appendBE(x)
        ilocData.appendBE(y)
        ilocData.append(contentsOf: [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00])
        return DSRecord(filename: filename, code: "Iloc", value: .blob(ilocData))
    }

    func serialized() -> Data {
        var record = Data()
        let utf16Count = filename.utf16.count
        record.appendBE(UInt32(utf16Count))
        record.appendUTF16BE(filename)

        let codeBytes = Array(code.utf8)
        precondition(codeBytes.count == 4, "Record code must be 4 ASCII bytes: \(code)")
        record.append(contentsOf: codeBytes)

        let typeBytes = Array(value.typeCode.utf8)
        precondition(typeBytes.count == 4, "Type code must be 4 ASCII bytes")
        record.append(contentsOf: typeBytes)

        value.appendPayload(to: &record)
        return record
    }
}

private func writeDSStore(records sortedRecords: [DSRecord], to outputURL: URL) throws {
    // Leaf node (Block #2, virtual offset 0x1000, size 4096)
    var leafData = Data()
    leafData.appendBE(UInt32(0)) // P = 0 (leaf node)
    leafData.appendBE(UInt32(sortedRecords.count))
    for rec in sortedRecords {
        leafData.append(rec.serialized())
    }
    guard leafData.count <= 4096 else {
        throw NSError(domain: "DSStoreGen", code: 20, userInfo: [
            NSLocalizedDescriptionKey: "B-tree leaf node (\(leafData.count) bytes) exceeds single 4096-byte page"
        ])
    }

    // Superblock (Block #1, virtual offset 0x0020, size 32)
    var superblock = Data()
    superblock.appendBE(UInt32(2))                    // root node block ID
    superblock.appendBE(UInt32(0))                    // B-tree levels (0 = root is leaf)
    superblock.appendBE(UInt32(sortedRecords.count))  // record count
    superblock.appendBE(UInt32(1))                    // node count
    superblock.appendBE(UInt32(0x1000))               // page size = 4096

    // Allocator bookkeeping (Block #0, virtual offset 0x2000, size 2048)
    var bookkeeping = Data()
    bookkeeping.appendBE(UInt32(3)) // num_blocks
    bookkeeping.appendBE(UInt32(0)) // unknown

    // 256 block addresses: Block 0 @ 0x2000 (2^11), Block 1 @ 0x0020 (2^5), Block 2 @ 0x1000 (2^12)
    bookkeeping.appendBE(UInt32(0x0000_200B))
    bookkeeping.appendBE(UInt32(0x0000_0025))
    bookkeeping.appendBE(UInt32(0x0000_100C))
    for _ in 0..<253 {
        bookkeeping.appendBE(UInt32(0))
    }

    // Directory table of contents: 1 entry ("DSDB" -> Block #1)
    bookkeeping.appendBE(UInt32(1))
    bookkeeping.append(UInt8(4))
    bookkeeping.append(contentsOf: Array("DSDB".utf8))
    bookkeeping.appendBE(UInt32(1))

    // Free lists for k = 0..31 in 2^14 (16 KiB) space
    let freeLists: [Int: [UInt32]] = [
        6: [0x0040],
        7: [0x0080],
        8: [0x0100],
        9: [0x0200],
        10: [0x0400],
        11: [0x0800, 0x2800],
        12: [0x3000],
    ]
    for k in 0..<32 {
        let offsets: [UInt32]
        if k >= 14 && k <= 30 {
            offsets = [UInt32(1) << k]
        } else {
            offsets = freeLists[k] ?? []
        }
        bookkeeping.appendBE(UInt32(offsets.count))
        for off in offsets {
            bookkeeping.appendBE(off)
        }
    }

    guard bookkeeping.count <= 2048 else {
        throw NSError(domain: "DSStoreGen", code: 21, userInfo: [
            NSLocalizedDescriptionKey: "Bookkeeping block (\(bookkeeping.count) bytes) exceeds 2048 bytes"
        ])
    }

    // File buffer: 4-byte preamble + 16384-byte buddy virtual space = 16388 bytes
    var fileBytes = Data(repeating: 0, count: 4 + 16384)
    func writeAtVirtual(_ vOffset: Int, _ chunk: Data) {
        let fOffset = 4 + vOffset
        fileBytes.replaceSubrange(fOffset..<(fOffset + chunk.count), with: chunk)
    }

    // Preamble 0..3
    var preamble = Data()
    preamble.appendBE(UInt32(1))
    fileBytes.replaceSubrange(0..<4, with: preamble)

    // Bud1 header at virtual 0x0000
    var bud1 = Data()
    bud1.append(contentsOf: Array("Bud1".utf8))
    bud1.appendBE(UInt32(0x2000))
    bud1.appendBE(UInt32(0x0800))
    bud1.appendBE(UInt32(0x2000))
    bud1.append(contentsOf: [UInt8](repeating: 0, count: 16))
    writeAtVirtual(0x0000, bud1)

    // Write blocks
    writeAtVirtual(0x0020, superblock)
    writeAtVirtual(0x1000, leafData)
    writeAtVirtual(0x2000, bookkeeping)

    try fileBytes.write(to: outputURL, options: .atomic)
}

// MARK: - Main

func run() throws {
    let args = Array(CommandLine.arguments.dropFirst())
    let includePBBk = args.contains("--include-pbbk")
    let positional = args.filter { !$0.hasPrefix("--") }

    guard let rawMountPoint = positional.first else {
        fputs("Usage: swift generate_dmg_dsstore.swift <mountPoint> [--include-pbbk]\n", stderr)
        exit(1)
    }

    let mountURL = URL(fileURLWithPath: rawMountPoint).standardizedFileURL
    let mountPoint = mountURL.path
    let folderName = ".background"
    let targetName = "background.tiff"
    let bgFolderPath = mountURL.appendingPathComponent(folderName).path
    let bgFilePath = mountURL.appendingPathComponent(folderName).appendingPathComponent(targetName).path

    guard FileManager.default.fileExists(atPath: bgFilePath) else {
        throw NSError(domain: "DSStoreGen", code: 1, userInfo: [
            NSLocalizedDescriptionKey: "Missing background image at \(bgFilePath)"
        ])
    }

    var folderStat = stat()
    guard lstat(bgFolderPath, &folderStat) == 0 else {
        throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .ENOENT)
    }
    var fileStat = stat()
    guard lstat(bgFilePath, &fileStat) == 0 else {
        throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .ENOENT)
    }

    let folderCNID = UInt32(truncatingIfNeeded: folderStat.st_ino)
    let targetCNID = UInt32(truncatingIfNeeded: fileStat.st_ino)
    let fileMacDate = macHFSEpochTimestamp(unixSeconds: Int64(fileStat.st_birthtimespec.tv_sec))

    let volValues = try mountURL.resourceValues(forKeys: [.volumeNameKey, .volumeCreationDateKey])
    let volName = volValues.volumeName ?? "Whisper"
    let volCreateUnix = Int64(volValues.volumeCreationDate?.timeIntervalSince1970 ?? 0)
    let volMacDate = macHFSEpochTimestamp(unixSeconds: volCreateUnix)

    let aliasData = buildAliasRecordV2(
        mountPoint: mountPoint,
        volName: volName,
        volMacDate: volMacDate,
        folderName: folderName,
        folderCNID: folderCNID,
        targetName: targetName,
        targetCNID: targetCNID,
        fileMacDate: fileMacDate
    )

    guard let bookmarkData = CFURLCreateBookmarkDataFromAliasRecord(
        kCFAllocatorDefault,
        aliasData as CFData
    )?.takeRetainedValue() as Data? else {
        throw NSError(domain: "DSStoreGen", code: 10, userInfo: [
            NSLocalizedDescriptionKey: "Failed to convert generated backgroundImageAlias to BookmarkData"
        ])
    }
    var isStale = false
    let resolvedURL = try URL(
        resolvingBookmarkData: bookmarkData,
        options: [.withoutUI, .withoutMounting],
        relativeTo: nil,
        bookmarkDataIsStale: &isStale
    )
    let expectedPath = URL(fileURLWithPath: bgFilePath).standardizedFileURL.path
    let resolvedPath = resolvedURL.standardizedFileURL.path
    guard resolvedPath == expectedPath else {
        throw NSError(domain: "DSStoreGen", code: 11, userInfo: [
            NSLocalizedDescriptionKey: "Alias resolution mismatch: got \(resolvedPath), expected \(expectedPath)"
        ])
    }
    print("✅ Verified live backgroundImageAlias resolution -> \(resolvedPath) (stale=\(isStale))")

    let bwspDict: [String: Any] = [
        "ContainerShowSidebar": false,
        "ShowPathbar": false,
        "ShowSidebar": false,
        "ShowStatusBar": false,
        "ShowTabView": false,
        "ShowToolbar": false,
        "SidebarWidth": 0,
        "WindowBounds": "{{220, 160}, {600, 408}}",
    ]
    let bwspData = try PropertyListSerialization.data(
        fromPropertyList: bwspDict,
        format: .binary,
        options: 0
    )

    let icvpDict: [String: Any] = [
        "viewOptionsVersion": 1,
        "backgroundType": 2,
        "backgroundColorRed": 0.945,
        "backgroundColorGreen": 0.961,
        "backgroundColorBlue": 0.988,
        "backgroundImageAlias": aliasData,
        "iconSize": 96.0,
        "textSize": 12.0,
        "gridSpacing": 100.0,
        "gridOffsetX": 0.0,
        "gridOffsetY": 0.0,
        "labelOnBottom": true,
        "showIconPreview": true,
        "showItemInfo": false,
        "arrangeBy": "none",
    ]
    let icvpData = try PropertyListSerialization.data(
        fromPropertyList: icvpDict,
        format: .binary,
        options: 0
    )

    var records: [DSRecord] = [
        DSRecord(filename: ".", code: "bwsp", value: .blob(bwspData)),
        DSRecord(filename: ".", code: "icvl", value: .type("icnv")),
        DSRecord(filename: ".", code: "icvp", value: .blob(icvpData)),
        DSRecord(filename: ".", code: "vSrn", value: .long(1)),
        DSRecord.iloc(filename: ".background", x: 2400, y: 2400),
        DSRecord.iloc(filename: ".fseventsd", x: 2500, y: 2400),
        DSRecord.iloc(filename: ".VolumeIcon.icns", x: 2600, y: 2400),
        DSRecord.iloc(filename: "Applications", x: 435, y: 182),
        DSRecord.iloc(filename: "Whisper.app", x: 165, y: 182),
    ]

    if includePBBk {
        let bookmark = try URL(fileURLWithPath: bgFilePath).bookmarkData()
        records.append(DSRecord(filename: ".", code: "pBBk", value: .blob(bookmark)))
    }

    records.sort { lhs, rhs in
        let lUnits = Array(lhs.filename.lowercased().utf16)
        let rUnits = Array(rhs.filename.lowercased().utf16)
        if lUnits != rUnits {
            return lUnits.lexicographicallyPrecedes(rUnits)
        }
        return Array(lhs.code.utf8).lexicographicallyPrecedes(Array(rhs.code.utf8))
    }

    let dsStoreURL = mountURL.appendingPathComponent(".DS_Store")
    try writeDSStore(records: records, to: dsStoreURL)
    print("✅ Generated .DS_Store (\(records.count) records, pBBk=\(includePBBk)) at \(dsStoreURL.path)")
}

try run()
