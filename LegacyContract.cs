using System;
using System.Threading;

namespace ArdorRgbControl {
 internal interface IRgbRawTransport {
  void Get(byte code, out uint type, out uint current, out uint maximum);
  void Write(byte code, uint value);
 }
 internal static class RgbProtocol {
  internal static uint Read(IRgbRawTransport transport, byte code, uint expectedMaximum) {
   uint type, current, maximum;
   transport.Get(code, out type, out current, out maximum);
   if (type != 1 || maximum != expectedMaximum || current > expectedMaximum)
    throw new InvalidOperationException("Ответ RGB-параметра отличается от проверенного. Команда не отправлена.");
   return current;
  }
  internal static uint Set(IRgbRawTransport transport, byte code, uint maximum, uint target) {
   if (Read(transport, code, maximum) == target) return target;
   transport.Write(code, target);
   uint actual = 0;
   for (int attempt = 0; attempt < 3; attempt++) {
    Thread.Sleep(150);
    actual = Read(transport, code, maximum);
    if (actual == target) return actual;
   }
   throw new InvalidOperationException("Монитор не подтвердил изменение подсветки. Текущее значение: " + actual);
  }
 }
 internal interface ILightControl {
  uint Read();
  uint Set(bool enabled);
  LightSettings ReadSettings();
 }
 internal static class LightCommand {
  internal static LightSettings Execute(ILightControl control, string flag) {
   switch (flag) {
    case "--on": control.Set(true); break;
    case "--off": control.Set(false); break;
    case "--toggle": control.Set(control.Read() == 0); break;
    case "--status": break;
    default: throw new ArgumentException("Неизвестная команда RGB.");
   }
   return control.ReadSettings();
  }
 }
}
