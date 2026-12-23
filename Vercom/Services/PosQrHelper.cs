using System.Globalization;
using QRCoder;

namespace VERCOM.Services;

/// <summary>
/// Cadenas de pago QR (Transfermovil/Enzona), espejo de `QrPaymentHelper` de Android:
/// el mismo texto que el terminal fisico imprime en pantalla, para que el cliente
/// escanee igual desde la web que desde la app.
/// </summary>
public static class PosQrHelper
{
    public static string Transfermovil(string? tarjeta, string? telefono)
    {
        var cleanCard = new string((tarjeta ?? string.Empty).Where(char.IsDigit).ToArray());
        var cleanPhone = new string((telefono ?? string.Empty).Where(char.IsDigit).ToArray());
        return $"TRANSFERMOVIL_ETECSA,TRANSFERENCIA,{cleanCard},{cleanPhone}";
    }

    public static string Enzona(string? comercioId, decimal monto, string? descripcion)
    {
        var desc = string.IsNullOrWhiteSpace(descripcion) ? "Venta POS" : descripcion.Trim();
        return string.Create(CultureInfo.InvariantCulture,
            $"enzona://payment/pay?merchant_id={comercioId}&amount={monto:0.00}&description={Uri.EscapeDataString(desc)}");
    }

    public static byte[] Png(string texto)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(texto, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(20);
    }
}
