import Foundation
import AppKit
import CryptoKit

/// Lightweight GitHub Releases version checker, SHA-256 verifier, and self-updater for macOS.
public final class UpdateManager: NSObject, ObservableObject, @unchecked Sendable {
    public static let shared = UpdateManager()

    public static let repoOwner = "luffytofo"
    public static let repoName = "Whisper"
    private static let latestReleaseURL = URL(string: "https://api.github.com/repos/\(repoOwner)/\(repoName)/releases/latest")!

    public struct ReleaseInfo: Equatable {
        public let version: String
        public let tagName: String
        public let htmlURL: URL
        public let downloadURL: URL
        public let sha256URL: URL?
        public let notes: String
    }

    public enum Status: Equatable {
        case idle
        case checking
        case upToDate
        case available(ReleaseInfo)
        case downloading(version: String, progress: Double)
        case installing(version: String)
        case error(String)
    }

    @Published public private(set) var status: Status = .idle

    public var currentVersion: String {
        (Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String)
            .flatMap { $0.isEmpty ? nil : $0 } ?? "2.0.0"
    }

    private var downloadTask: URLSessionDownloadTask?
    private var activeRelease: ReleaseInfo?
    private lazy var downloadSession: URLSession = {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = 30
        cfg.timeoutIntervalForResource = 600
        return URLSession(configuration: cfg, delegate: self, delegateQueue: nil)
    }()

    private override init() {
        super.init()
    }

    /// Compares two semantic version strings (e.g. "2.1.0" > "2.0.0").
    public static func isNewerVersion(_ remote: String, than local: String) -> Bool {
        let r = parseVersion(remote)
        let l = parseVersion(local)
        let count = max(r.count, l.count)
        for i in 0..<count {
            let rv = i < r.count ? r[i] : 0
            let lv = i < l.count ? l[i] : 0
            if rv != lv { return rv > lv }
        }
        return false
    }

    private static func parseVersion(_ raw: String) -> [Int] {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "^[vV]", with: "", options: .regularExpression)
        let core = trimmed.split(separator: "-", maxSplits: 1).first.map(String.init) ?? trimmed
        return core.split(separator: ".").map { Int($0) ?? 0 }
    }

    public func checkForUpdates(silent: Bool = false) {
        DispatchQueue.main.async {
            if case .downloading = self.status { return }
            if case .installing = self.status { return }
            if case .checking = self.status { return }
            if !silent {
                self.status = .checking
            }
        }

        var req = URLRequest(url: Self.latestReleaseURL, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 12)
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        req.setValue("Whisper/\(currentVersion) (macOS)", forHTTPHeaderField: "User-Agent")

        URLSession.shared.dataTask(with: req) { [weak self] data, response, err in
            guard let self else { return }
            if let err {
                self.handleCheckFailure(silent: silent, message: "网络异常：\(err.localizedDescription)")
                return
            }
            guard let http = response as? HTTPURLResponse else {
                self.handleCheckFailure(silent: silent, message: "无法连接 GitHub")
                return
            }
            if http.statusCode == 404 {
                self.finishUpToDate(silent: silent)
                return
            }
            guard (200...299).contains(http.statusCode), let data else {
                self.handleCheckFailure(silent: silent, message: "检查失败 (HTTP \(http.statusCode))")
                return
            }

            do {
                let decoded = try JSONDecoder().decode(GitHubReleaseDTO.self, from: data)
                let remoteVer = decoded.tagName.trimmingCharacters(in: .whitespacesAndNewlines)
                    .replacingOccurrences(of: "^[vV]", with: "", options: .regularExpression)
                guard Self.isNewerVersion(remoteVer, than: self.currentVersion) else {
                    self.finishUpToDate(silent: silent)
                    return
                }

                guard let dmgAsset = decoded.assets.first(where: { $0.name.lowercased().hasSuffix(".dmg") }),
                      let dlURL = URL(string: dmgAsset.browserDownloadURL),
                      let htmlURL = URL(string: decoded.htmlURL) else {
                    self.handleCheckFailure(silent: silent, message: "新版本尚未上传 macOS 安装包")
                    return
                }

                let shaURL = decoded.assets
                    .first(where: { $0.name.lowercased() == "\(dmgAsset.name.lowercased()).sha256" })
                    .flatMap { URL(string: $0.browserDownloadURL) }

                let info = ReleaseInfo(
                    version: remoteVer,
                    tagName: decoded.tagName,
                    htmlURL: htmlURL,
                    downloadURL: dlURL,
                    sha256URL: shaURL,
                    notes: decoded.body ?? ""
                )
                DispatchQueue.main.async {
                    self.status = .available(info)
                }
            } catch {
                self.handleCheckFailure(silent: silent, message: "解析版本信息失败")
            }
        }.resume()
    }

    public func downloadAndInstall(_ release: ReleaseInfo) {
        DispatchQueue.main.async {
            if case .downloading = self.status { return }
            if case .installing = self.status { return }
            self.activeRelease = release
            self.status = .downloading(version: release.version, progress: 0)
            var req = URLRequest(url: release.downloadURL, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 30)
            req.setValue("Whisper/\(self.currentVersion) (macOS)", forHTTPHeaderField: "User-Agent")
            let task = self.downloadSession.downloadTask(with: req)
            self.downloadTask = task
            task.resume()
        }
    }

    private func handleCheckFailure(silent: Bool, message: String) {
        DispatchQueue.main.async {
            if silent {
                if case .checking = self.status { self.status = .idle }
            } else {
                self.status = .error(message)
            }
        }
    }

    private func finishUpToDate(silent: Bool) {
        DispatchQueue.main.async {
            if silent {
                if case .checking = self.status { self.status = .idle }
            } else {
                self.status = .upToDate
                DispatchQueue.main.asyncAfter(deadline: .now() + 4.0) { [weak self] in
                    guard let self else { return }
                    if case .upToDate = self.status {
                        self.status = .idle
                    }
                }
            }
        }
    }

    private func installDownloadedDMG(at dmgPath: URL, release: ReleaseInfo) {
        DispatchQueue.main.async {
            self.status = .installing(version: release.version)
        }

        DispatchQueue.global(qos: .userInitiated).async {
            // 1. Optional SHA-256 verification against release .sha256 asset
            if let shaURL = release.sha256URL {
                if let expectedHash = self.fetchExpectedSHA256(from: shaURL),
                   let actualHash = self.computeFileSHA256(at: dmgPath),
                   expectedHash != actualHash {
                    DispatchQueue.main.async {
                        self.status = .error("安装包 SHA-256 校验失败，已中止更新")
                    }
                    return
                }
            }

            // 2. Mount DMG silently and extract Whisper.app
            let fm = FileManager.default
            let workDir = dmgPath.deletingLastPathComponent()
            let mountPoint = workDir.appendingPathComponent("mnt", isDirectory: true)
            let stagedApp = workDir.appendingPathComponent("Whisper.app", isDirectory: true)

            try? fm.createDirectory(at: mountPoint, withIntermediateDirectories: true)
            let attachOK = self.runProcess("/usr/bin/hdiutil", args: [
                "attach", "-nobrowse", "-readonly", "-quiet",
                "-mountpoint", mountPoint.path, dmgPath.path
            ])
            guard attachOK else {
                NSWorkspace.shared.open(dmgPath)
                DispatchQueue.main.async { self.status = .idle }
                return
            }

            let mountedApp = mountPoint.appendingPathComponent("Whisper.app", isDirectory: true)
            var copyOK = false
            if fm.fileExists(atPath: mountedApp.path) {
                try? fm.removeItem(at: stagedApp)
                copyOK = self.runProcess("/usr/bin/ditto", args: [mountedApp.path, stagedApp.path])
            }
            _ = self.runProcess("/usr/bin/hdiutil", args: ["detach", "-quiet", mountPoint.path])

            guard copyOK, fm.fileExists(atPath: stagedApp.path) else {
                NSWorkspace.shared.open(dmgPath)
                DispatchQueue.main.async { self.status = .idle }
                return
            }

            // 3. Determine writable install target (.app bundle)
            let bundleURL = Bundle.main.bundleURL
            let targetAppPath: String
            if bundleURL.pathExtension == "app" && fm.isWritableFile(atPath: bundleURL.deletingLastPathComponent().path) {
                targetAppPath = bundleURL.path
            } else if fm.isWritableFile(atPath: "/Applications") {
                targetAppPath = "/Applications/Whisper.app"
            } else {
                NSWorkspace.shared.open(dmgPath)
                DispatchQueue.main.async { self.status = .idle }
                return
            }

            // 4. Spawn detached updater shell script to swap bundle & relaunch after we quit
            let pid = ProcessInfo.processInfo.processIdentifier
            let scriptPath = workDir.appendingPathComponent("apply_update.sh")
            let script = """
            #!/bin/sh
            PID=\(pid)
            while kill -0 "$PID" 2>/dev/null; do sleep 0.2; done
            rm -rf \(Self.shellQuote(targetAppPath))
            mv \(Self.shellQuote(stagedApp.path)) \(Self.shellQuote(targetAppPath))
            /usr/bin/xattr -dr com.apple.quarantine \(Self.shellQuote(targetAppPath)) 2>/dev/null || true
            /usr/bin/tccutil reset Accessibility com.whisper.macos 2>/dev/null || true
            /usr/bin/open -a \(Self.shellQuote(targetAppPath))
            rm -rf \(Self.shellQuote(workDir.path))
            """
            do {
                try script.write(to: scriptPath, atomically: true, encoding: .utf8)
                try fm.setAttributes([.posixPermissions: 0o755], ofItemAtPath: scriptPath.path)
                let proc = Process()
                proc.executableURL = URL(fileURLWithPath: "/bin/sh")
                proc.arguments = [scriptPath.path]
                try proc.run()
                DispatchQueue.main.async {
                    NSApp.terminate(nil)
                }
            } catch {
                NSWorkspace.shared.open(dmgPath)
                DispatchQueue.main.async {
                    self.status = .error("自动替换失败，已打开安装包")
                }
            }
        }
    }

    private func fetchExpectedSHA256(from url: URL) -> String? {
        var req = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 10)
        req.setValue("Whisper/\(currentVersion) (macOS)", forHTTPHeaderField: "User-Agent")
        let sem = DispatchSemaphore(value: 0)
        var result: String?
        URLSession.shared.dataTask(with: req) { data, _, _ in
            if let data, let text = String(data: data, encoding: .utf8) {
                let token = text.trimmingCharacters(in: .whitespacesAndNewlines)
                    .split(whereSeparator: { $0.isWhitespace })
                    .first.map(String.init)?.lowercased()
                if let token, token.count == 64 {
                    result = token
                }
            }
            sem.signal()
        }.resume()
        _ = sem.wait(timeout: .now() + 10)
        return result
    }

    private func computeFileSHA256(at url: URL) -> String? {
        guard let fh = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? fh.close() }
        var hasher = SHA256()
        while autoreleasepool(invoking: {
            let chunk = fh.readData(ofLength: 65536)
            if chunk.isEmpty { return false }
            hasher.update(data: chunk)
            return true
        }) {}
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    private func runProcess(_ path: String, args: [String]) -> Bool {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: path)
        p.arguments = args
        p.standardOutput = FileHandle.nullDevice
        p.standardError = FileHandle.nullDevice
        do {
            try p.run()
            p.waitUntilExit()
            return p.terminationStatus == 0
        } catch {
            return false
        }
    }

    private static func shellQuote(_ s: String) -> String {
        "'" + s.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }

    private struct GitHubReleaseDTO: Decodable {
        let tagName: String
        let htmlURL: String
        let body: String?
        let assets: [AssetDTO]

        enum CodingKeys: String, CodingKey {
            case tagName = "tag_name"
            case htmlURL = "html_url"
            case body
            case assets
        }

        struct AssetDTO: Decodable {
            let name: String
            let browserDownloadURL: String

            enum CodingKeys: String, CodingKey {
                case name
                case browserDownloadURL = "browser_download_url"
            }
        }
    }
}

extension UpdateManager: URLSessionDownloadDelegate {
    public func urlSession(
        _ session: URLSession,
        downloadTask: URLSessionDownloadTask,
        didWriteData bytesWritten: Int64,
        totalBytesWritten: Int64,
        totalBytesExpectedToWrite: Int64
    ) {
        guard let ver = activeRelease?.version else { return }
        let progress: Double = totalBytesExpectedToWrite > 0
            ? min(1.0, max(0.0, Double(totalBytesWritten) / Double(totalBytesExpectedToWrite)))
            : 0
        DispatchQueue.main.async {
            self.status = .downloading(version: ver, progress: progress)
        }
    }

    public func urlSession(
        _ session: URLSession,
        downloadTask: URLSessionDownloadTask,
        didFinishDownloadingTo location: URL
    ) {
        guard let release = activeRelease else { return }
        let fm = FileManager.default
        let workDir = fm.temporaryDirectory.appendingPathComponent("Whisper-Update-\(release.version)-\(UUID().uuidString.prefix(6))", isDirectory: true)
        let dmgDest = workDir.appendingPathComponent("Whisper.dmg")
        do {
            try fm.createDirectory(at: workDir, withIntermediateDirectories: true)
            try fm.moveItem(at: location, to: dmgDest)
            installDownloadedDMG(at: dmgDest, release: release)
        } catch {
            DispatchQueue.main.async {
                self.status = .error("保存安装包失败")
            }
        }
    }

    public func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        guard let error else { return }
        DispatchQueue.main.async {
            self.status = .error("下载失败：\(error.localizedDescription)")
        }
    }
}
