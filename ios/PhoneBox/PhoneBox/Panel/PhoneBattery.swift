import UIKit

/// The iPhone's own battery for the panel's `Android.battery()`: the clock status line, the Phone battery widget,
/// the battery list and the agent's charge guard read it there, as they do on Android.
///
/// iOS gives the level and whether a charger is attached, nothing more: no temperature, no charger type and no
/// view of the USB data link, so those fields are left out and the panel shows only what it has.
final class PhoneBattery {
    private var observers: [NSObjectProtocol] = []

    /// The fields of the Android bridge that iOS can fill; `level` is -1 when iOS does not know it (the Simulator).
    static func snapshot() -> [String: Any] {
        let level = UIDevice.current.batteryLevel
        let state = UIDevice.current.batteryState
        return [
            "level": level < 0 ? -1 : Int((level * 100).rounded()),
            "plugged": state == .charging || state == .full,
        ]
    }

    static func json() -> String {
        guard let data = try? JSONSerialization.data(withJSONObject: snapshot()) else { return "{}" }
        return String(decoding: data, as: UTF8.self)
    }

    /// Turns battery monitoring on (iOS reports no level without it) and calls `onChange` whenever the level or the
    /// charging state changes, and when the app comes back to the front.
    func start(onChange: @escaping () -> Void) {
        UIDevice.current.isBatteryMonitoringEnabled = true
        guard observers.isEmpty else { return }
        let names = [
            UIDevice.batteryLevelDidChangeNotification,
            UIDevice.batteryStateDidChangeNotification,
            UIApplication.willEnterForegroundNotification,
        ]
        observers = names.map { name in
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { _ in onChange() }
        }
    }

    /// Monitoring stays on: when the panel is built again, the new one may start before this one stops.
    func stop() {
        observers.forEach { NotificationCenter.default.removeObserver($0) }
        observers.removeAll()
    }
}
