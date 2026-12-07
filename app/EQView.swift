import SwiftUI

/// Equalizer for a device's mix: response curve with a draggable handle per band, presets, bypass.
struct EQSheet: View {
    @Binding var d: VDev
    @Environment(\.dismiss) private var dismiss
    @State private var active: Int?
    private let lo = 20.0, hi = 20000.0, plotH: CGFloat = 220

    private func x(_ hz: Double, _ w: CGFloat) -> CGFloat { w * CGFloat(log(hz / lo) / log(hi / lo)) }
    private func y(_ db: Double) -> CGFloat { plotH * CGFloat(0.5 - db / Double(2 * EQ.range)) }
    private func label(_ f: Float) -> String { f >= 1000 ? "\(Int(f / 1000)) kHz" : "\(Int(f)) Hz" }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                Text("Equalizer").font(.title2.bold()); Text(d.name).foregroundStyle(.secondary)
                Spacer()
                Menu("Presets") {
                    ForEach(EQ.presets, id: \.name) { pr in Button(pr.name) { d.eq = pr.db; d.eqOn = true } }
                }.fixedSize()
                Toggle("On", isOn: $d.eqOn).toggleStyle(.switch).tint(Theme.teal)
            }
            GeometryReader { g in
                let w = g.size.width
                ZStack(alignment: .topLeading) {
                    RoundedRectangle(cornerRadius: 8).fill(Theme.card)
                    Canvas { c, size in
                        for db in stride(from: -Int(EQ.range), through: Int(EQ.range), by: 6) {   // dB grid
                            var p = Path(); p.move(to: CGPoint(x: 0, y: y(Double(db)))); p.addLine(to: CGPoint(x: size.width, y: y(Double(db))))
                            c.stroke(p, with: .color(.secondary.opacity(db == 0 ? 0.6 : 0.2)), lineWidth: 1)
                            c.draw(Text("\(db > 0 ? "+" : "")\(db)").font(.system(size: 9)).foregroundStyle(.secondary), at: CGPoint(x: 14, y: y(Double(db)) - 6))
                        }
                        for f in [50.0, 100, 200, 500, 1000, 2000, 5000, 10000] {                 // frequency grid
                            var p = Path(); p.move(to: CGPoint(x: x(f, size.width), y: 0)); p.addLine(to: CGPoint(x: x(f, size.width), y: plotH))
                            c.stroke(p, with: .color(.secondary.opacity(0.15)), lineWidth: 1)
                        }
                        var curve = Path()
                        for i in 0...160 {
                            let hz = lo * pow(hi / lo, Double(i) / 160)
                            let pt = CGPoint(x: x(hz, size.width), y: y(d.eqOn ? EQ.response(d.eq, hz: hz) : 0))
                            i == 0 ? curve.move(to: pt) : curve.addLine(to: pt)
                        }
                        var fill = curve; fill.addLine(to: CGPoint(x: size.width, y: y(0))); fill.addLine(to: CGPoint(x: 0, y: y(0))); fill.closeSubpath()
                        c.fill(fill, with: .color(Theme.teal.opacity(0.25)))
                        c.stroke(curve, with: .color(Theme.teal), lineWidth: 2)
                    }
                    ForEach(EQ.freqs.indices, id: \.self) { i in
                        Circle().fill(active == i ? Theme.teal : Color.white).overlay(Circle().stroke(Theme.teal, lineWidth: 2))
                            .frame(width: 14, height: 14)
                            .position(x: x(Double(EQ.freqs[i]), w), y: y(Double(d.eq[i])))
                            .accessibilityElement().accessibilityLabel("EQ \(label(EQ.freqs[i]))").accessibilityValue("\(Int(d.eq[i])) dB")
                            .accessibilityAdjustableAction { dir in
                                d.eq[i] = min(EQ.range, max(-EQ.range, d.eq[i] + (dir == .increment ? 1 : -1)))
                            }
                    }
                }
                .contentShape(Rectangle())
                .opacity(d.eqOn ? 1 : 0.5)
                .gesture(DragGesture(minimumDistance: 0).onChanged { v in    // grab the band nearest to where the drag began, move it up / down
                    if active == nil {
                        active = EQ.freqs.indices.min { abs(x(Double(EQ.freqs[$0]), w) - v.startLocation.x) < abs(x(Double(EQ.freqs[$1]), w) - v.startLocation.x) }
                    }
                    if let i = active {
                        let db = (0.5 - Double(v.location.y / plotH)) * Double(2 * EQ.range)
                        d.eq[i] = Float(min(Double(EQ.range), max(-Double(EQ.range), (db * 2).rounded() / 2)))   // 0.5 dB steps
                        d.eqOn = true
                    }
                }.onEnded { _ in active = nil })
            }.frame(height: plotH)
            HStack {
                ForEach(EQ.freqs.indices, id: \.self) { i in
                    VStack(spacing: 2) {
                        Text(String(format: "%+.1f dB", d.eq[i])).font(.callout.monospacedDigit())
                        Text(label(EQ.freqs[i])).font(.caption).foregroundStyle(.secondary)
                    }.frame(maxWidth: .infinity)
                }
            }
            Text("Drag a point up or down. Applies to everything this device mixes, including its monitors.").font(.caption).foregroundStyle(.secondary)
            HStack {
                Button("Reset") { d.eq = Array(repeating: 0, count: EQ.freqs.count) }.disabled(d.eq.allSatisfy { $0 == 0 })
                Spacer()
                Button("Done") { dismiss() }.keyboardShortcut(.defaultAction)
            }
        }.padding(20).frame(width: 540)
    }
}
