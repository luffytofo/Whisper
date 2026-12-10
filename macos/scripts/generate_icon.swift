import SwiftUI
import AppKit
import ImageIO

/// Single continuous closed path for speech bubble + organic tail (zero internal stroke seam!).
struct SpeechBubbleShape: Shape {
    var cornerRadius: CGFloat
    var tailOnLeft: Bool

    func path(in rect: CGRect) -> Path {
        let bodyH = rect.height * 0.83
        let r = min(cornerRadius, min(rect.width, bodyH) * 0.45)
        let left = rect.minX
        let right = rect.maxX
        let top = rect.minY
        let bottom = rect.minY + bodyH

        var p = Path()
        p.move(to: CGPoint(x: left + r, y: top))
        p.addLine(to: CGPoint(x: right - r, y: top))
        p.addArc(
            center: CGPoint(x: right - r, y: top + r),
            radius: r,
            startAngle: .degrees(-90),
            endAngle: .degrees(0),
            clockwise: false
        )
        p.addLine(to: CGPoint(x: right, y: bottom - r))
        p.addArc(
            center: CGPoint(x: right - r, y: bottom - r),
            radius: r,
            startAngle: .degrees(0),
            endAngle: .degrees(90),
            clockwise: false
        )

        if tailOnLeft {
            let tailRightX = left + rect.width * 0.34
            let tailLeftX = left + rect.width * 0.20
            let tipX = left + rect.width * 0.12
            let tipY = rect.maxY

            p.addLine(to: CGPoint(x: tailRightX, y: bottom))
            p.addQuadCurve(
                to: CGPoint(x: tipX, y: tipY),
                control: CGPoint(x: tailRightX - rect.width * 0.06, y: tipY - rect.height * 0.02)
            )
            p.addQuadCurve(
                to: CGPoint(x: tailLeftX, y: bottom),
                control: CGPoint(x: tailLeftX - rect.width * 0.01, y: bottom + rect.height * 0.09)
            )
        } else {
            let tailRightX = left + rect.width * 0.80
            let tailLeftX = left + rect.width * 0.66
            let tipX = left + rect.width * 0.88
            let tipY = rect.maxY

            p.addLine(to: CGPoint(x: tailRightX, y: bottom))
            p.addQuadCurve(
                to: CGPoint(x: tipX, y: tipY),
                control: CGPoint(x: tailRightX + rect.width * 0.01, y: bottom + rect.height * 0.09)
            )
            p.addQuadCurve(
                to: CGPoint(x: tailLeftX, y: bottom),
                control: CGPoint(x: tailLeftX + rect.width * 0.06, y: tipY - rect.height * 0.02)
            )
        }

        p.addLine(to: CGPoint(x: left + r, y: bottom))
        p.addArc(
            center: CGPoint(x: left + r, y: bottom - r),
            radius: r,
            startAngle: .degrees(90),
            endAngle: .degrees(180),
            clockwise: false
        )
        p.addLine(to: CGPoint(x: left, y: top + r))
        p.addArc(
            center: CGPoint(x: left + r, y: top + r),
            radius: r,
            startAngle: .degrees(180),
            endAngle: .degrees(270),
            clockwise: false
        )
        p.closeSubpath()
        return p
    }
}

struct WhisperAppIconView: View {
    var body: some View {
        ZStack {
            ZStack {
                // 1. Deep Apple Tahoe / Liquid Glass base gradient
                RoundedRectangle(cornerRadius: 185, style: .continuous)
                    .fill(
                        LinearGradient(
                            colors: [
                                Color(red: 0.07, green: 0.10, blue: 0.24),
                                Color(red: 0.11, green: 0.19, blue: 0.44),
                                Color(red: 0.09, green: 0.30, blue: 0.56)
                            ],
                            startPoint: .topLeading,
                            endPoint: .bottomTrailing
                        )
                    )

                // 2. Ambient aurora mesh glows
                Circle()
                    .fill(
                        RadialGradient(
                            colors: [
                                Color(red: 0.52, green: 0.44, blue: 0.98).opacity(0.55),
                                Color.clear
                            ],
                            center: .center,
                            startRadius: 10,
                            endRadius: 380
                        )
                    )
                    .frame(width: 760, height: 760)
                    .offset(x: -190, y: -210)

                Circle()
                    .fill(
                        RadialGradient(
                            colors: [
                                Color(red: 0.16, green: 0.84, blue: 0.88).opacity(0.52),
                                Color.clear
                            ],
                            center: .center,
                            startRadius: 10,
                            endRadius: 400
                        )
                    )
                    .frame(width: 800, height: 800)
                    .offset(x: 200, y: 210)

                // 3. Top Liquid Glass curved light sheen
                Ellipse()
                    .fill(
                        LinearGradient(
                            colors: [
                                Color.white.opacity(0.20),
                                Color.white.opacity(0.02),
                                Color.clear
                            ],
                            startPoint: .top,
                            endPoint: .bottom
                        )
                    )
                    .frame(width: 780, height: 420)
                    .offset(y: -230)

                // 4. Secondary translucent Liquid Glass bubble (back-right)
                ZStack {
                    SpeechBubbleShape(cornerRadius: 78, tailOnLeft: false)
                        .fill(
                            LinearGradient(
                                colors: [
                                    Color(red: 0.52, green: 0.88, blue: 1.0).opacity(0.40),
                                    Color(red: 0.36, green: 0.54, blue: 0.96).opacity(0.22)
                                ],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            )
                        )
                    SpeechBubbleShape(cornerRadius: 78, tailOnLeft: false)
                        .stroke(
                            LinearGradient(
                                colors: [
                                    Color.white.opacity(0.56),
                                    Color.white.opacity(0.14)
                                ],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            ),
                            style: StrokeStyle(lineWidth: 4.5, lineJoin: .round)
                        )
                }
                .frame(width: 372, height: 318)
                .offset(x: 106, y: -72)
                .shadow(color: Color.black.opacity(0.22), radius: 22, x: 0, y: 14)

                // 5. Primary luminous frosted Liquid Glass bubble (front-left)
                ZStack {
                    SpeechBubbleShape(cornerRadius: 94, tailOnLeft: true)
                        .fill(
                            LinearGradient(
                                colors: [
                                    Color.white.opacity(0.96),
                                    Color(red: 0.89, green: 0.95, blue: 1.0).opacity(0.85)
                                ],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            )
                        )

                    SpeechBubbleShape(cornerRadius: 94, tailOnLeft: true)
                        .stroke(
                            LinearGradient(
                                colors: [
                                    Color.white,
                                    Color.white.opacity(0.45)
                                ],
                                startPoint: .top,
                                endPoint: .bottom
                            ),
                            style: StrokeStyle(lineWidth: 5, lineJoin: .round)
                        )

                    // 6. Sculpted acoustic whisper waveform inside the primary bubble
                    HStack(spacing: 28) {
                        waveCapsule(height: 54)
                        waveCapsule(height: 112)
                        waveCapsule(height: 158)
                        waveCapsule(height: 104)
                        waveCapsule(height: 50)
                    }
                    .offset(y: -30)
                }
                .frame(width: 466, height: 400)
                .offset(x: -52, y: 42)
                .shadow(color: Color(red: 0.03, green: 0.07, blue: 0.20).opacity(0.36), radius: 32, x: 0, y: 20)

                // 7. Outer Liquid Glass squircle specular rim
                RoundedRectangle(cornerRadius: 185, style: .continuous)
                    .strokeBorder(
                        LinearGradient(
                            colors: [
                                Color.white.opacity(0.42),
                                Color.white.opacity(0.12),
                                Color.white.opacity(0.05),
                                Color.white.opacity(0.20)
                            ],
                            startPoint: .topLeading,
                            endPoint: .bottomTrailing
                        ),
                        lineWidth: 4
                    )
            }
            .frame(width: 824, height: 824)
            .clipShape(RoundedRectangle(cornerRadius: 185, style: .continuous))
            .shadow(color: Color.black.opacity(0.34), radius: 26, x: 0, y: 14)
        }
        .frame(width: 1024, height: 1024)
    }

    private func waveCapsule(height: CGFloat) -> some View {
        Capsule(style: .continuous)
            .fill(
                LinearGradient(
                    colors: [
                        Color(red: 0.24, green: 0.28, blue: 0.78),
                        Color(red: 0.11, green: 0.52, blue: 0.92),
                        Color(red: 0.05, green: 0.72, blue: 0.85)
                    ],
                    startPoint: .top,
                    endPoint: .bottom
                )
            )
            .frame(width: 30, height: height)
    }
}

@MainActor
func generateAppIcon(outputDir: String) throws {
    let fm = FileManager.default
    try fm.createDirectory(atPath: outputDir, withIntermediateDirectories: true)

    let renderer = ImageRenderer(content: WhisperAppIconView())
    renderer.scale = 1.0
    guard let masterCG = renderer.cgImage else {
        fputs("Failed to render 1024x1024 icon CGImage\n", stderr)
        exit(1)
    }

    let sizes = [16, 32, 64, 128, 256, 512, 1024]
    let icnsURL = URL(fileURLWithPath: "\(outputDir)/AppIcon.icns")
    guard let dest = CGImageDestinationCreateWithURL(
        icnsURL as CFURL,
        "com.apple.icns" as CFString,
        sizes.count,
        nil
    ) else {
        fputs("Failed to create ICNS destination\n", stderr)
        exit(1)
    }

    let colorSpace = CGColorSpace(name: CGColorSpace.sRGB)!
    for px in sizes {
        guard let ctx = CGContext(
            data: nil,
            width: px,
            height: px,
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: colorSpace,
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else {
            continue
        }
        ctx.interpolationQuality = .high
        ctx.draw(masterCG, in: CGRect(x: 0, y: 0, width: px, height: px))
        guard let scaledCG = ctx.makeImage() else { continue }
        CGImageDestinationAddImage(dest, scaledCG, nil)
    }

    guard CGImageDestinationFinalize(dest) else {
        fputs("Failed to finalize AppIcon.icns\n", stderr)
        exit(1)
    }

    try? fm.removeItem(atPath: "\(outputDir)/AppIcon.iconset")
    print("✅ Generated native AppIcon.icns at \(icnsURL.path)")
}

let outDir = CommandLine.arguments.count > 1
    ? CommandLine.arguments[1]
    : FileManager.default.currentDirectoryPath

try MainActor.assumeIsolated {
    try generateAppIcon(outputDir: outDir)
}
