using YoyoClawCompanion.Plugins;
int checks = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); checks++; }
var ordinary = new PluginHeartbeatDeadline(0);
for (int now = 2000; now <= 10000; now += 2000) Check(!ordinary.Expired(now, 0), "ordinary deadline does not expire early at " + now);
Check(ordinary.Expired(12000, 0), "an unresponsive worker still expires during normal scheduling");
var wake = new PluginHeartbeatDeadline(0);
wake.Expired(2000, 0);
long resumed = 60 * 60 * 1000;
Check(!wake.Expired(resumed, 0), "an hour of host suspension cannot instantly fault the worker");
for (int elapsed = 2000; elapsed <= 10000; elapsed += 2000) wake.Expired(resumed + elapsed, 0);
Check(wake.Expired(resumed + 12000, 0), "an actually unresponsive worker expires after the bounded resume grace");
var responsive = new PluginHeartbeatDeadline(0);
responsive.Expired(resumed, 0);
Check(!responsive.Expired(resumed + 2000, resumed + 1000) && !responsive.Expired(resumed + 4000, resumed + 3000), "new post-resume replies keep a healthy worker active");
Check(!responsive.Expired(resumed * 2, resumed + 3000), "a second scheduling suspension receives its own bounded grace");
Console.WriteLine($"{checks} heartbeat deadline checks passed; no timers or desktop operations.");
