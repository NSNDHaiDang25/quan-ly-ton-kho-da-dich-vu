using System.Globalization;
using InventorySystem.Client.Api;

namespace InventorySystem.Client.Cli;

/// <summary>Một lệnh đã phân tích từ tham số dòng lệnh.</summary>
public abstract record CliCommand(bool Json)
{
    public sealed record Help() : CliCommand(false);

    public sealed record Health(bool Json) : CliCommand(Json);

    public sealed record Products(bool Json) : CliCommand(Json);

    public sealed record CreateOrder(string CustomerName, IReadOnlyList<CreateOrderLine> Items, bool Json) : CliCommand(Json);

    public sealed record GetOrder(Guid OrderId, bool Json) : CliCommand(Json);
}

/// <summary>Lỗi cú pháp khi phân tích tham số dòng lệnh (client thoát với <see cref="ExitCodes.Usage"/>).</summary>
public sealed class CliUsageException(string message) : Exception(message);

/// <summary>
/// Phân tích tham số dòng lệnh của client:
/// <code>
///   health
///   products
///   order create --customer &lt;tên&gt; --item &lt;mã&gt;:&lt;số lượng&gt; [--item ...]
///   order get &lt;mã đơn&gt;
///   help
/// </code>
/// Tuỳ chọn chung: <c>--json</c> in nguyên nội dung JSON Order API trả về (để dùng với jq), <c>-h</c>/<c>--help</c>.
/// </summary>
public static class CliParser
{
    public const string Usage = """
        Cách dùng:
          Client                                    Menu tương tác (không kèm tham số)
          Client health                             Kiểm tra Order API (GET /health)
          Client products                           Xem tồn kho dạng bảng (GET /products)
          Client order create --customer <tên> --item <mã>:<số lượng> [--item ...]
                                                    Tạo đơn hàng (POST /orders)
          Client order get <mã đơn>                 Tra cứu đơn hàng (GET /orders/{id})
          Client help                               Hướng dẫn này

        Tuỳ chọn:
          -c, --customer <tên>     Tên khách hàng (đặt trong ngoặc kép nếu có dấu cách)
          -i, --item <mã>:<sl>     Một dòng hàng, ví dụ P001:2; lặp lại cho nhiều dòng
          --json                   In nguyên JSON Order API trả về thay cho bảng
          -h, --help               Hướng dẫn

        Ví dụ:
          Client order create --customer "Nguyễn Văn A" --item P001:2 --item P002:1
          Client order get 0193c1f2-0000-7000-8000-000000000000 --json

        Mã thoát:
          0 thành công (đơn Confirmed)    1 lỗi khác                2 sai cú pháp lệnh
          3 lỗi kết nối/hết thời gian chờ 4 dữ liệu không hợp lệ (400)
          5 không tìm thấy (404)          6 đơn bị từ chối - thiếu hàng (409)
          7 dịch vụ tạm thời không khả dụng (503; đơn Failed được tự thử lại)

        Biến môi trường: ORDER_API_URL (mặc định http://localhost:5020), ORDER_API_TIMEOUT_SECONDS (mặc định 15).
        """;

    public static CliCommand Parse(IReadOnlyList<string> args)
    {
        var json = false;
        var help = false;
        string? customer = null;
        var items = new List<CreateOrderLine>();
        var positional = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];

            // Cho phép cả dạng --customer=Tên và --item=P001:2.
            string? inlineValue = null;
            var eq = arg.IndexOf('=');
            if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 2)
            {
                inlineValue = arg[(eq + 1)..];
                arg = arg[..eq];
            }

            switch (arg)
            {
                case "--json":
                    json = true;
                    break;
                case "-h" or "--help":
                    help = true;
                    break;
                case "-c" or "--customer":
                    customer = inlineValue ?? NextValue(args, ref i, arg);
                    break;
                case "-i" or "--item":
                    items.Add(ParseItem(inlineValue ?? NextValue(args, ref i, arg)));
                    break;
                case "--":
                    positional.AddRange(args.Skip(i + 1));
                    i = args.Count;
                    break;
                default:
                    if (arg.StartsWith('-') && arg.Length > 1)
                    {
                        throw new CliUsageException($"Tuỳ chọn không hợp lệ: {arg}");
                    }

                    positional.Add(arg);
                    break;
            }
        }

        if (help || positional.Count == 0 || positional[0] == "help")
        {
            return new CliCommand.Help();
        }

        var command = positional[0].ToLowerInvariant();
        var rest = positional.Skip(1).ToList();
        CliCommand result = command switch
        {
            "health" => NoArguments(rest, "health", new CliCommand.Health(json)),
            "products" => NoArguments(rest, "products", new CliCommand.Products(json)),
            "order" => ParseOrder(rest, customer, items, json),
            _ => throw new CliUsageException($"Lệnh không hợp lệ: {positional[0]}"),
        };

        // --customer/--item chỉ có nghĩa với 'order create'.
        if (result is not CliCommand.CreateOrder && (customer is not null || items.Count > 0))
        {
            throw new CliUsageException("--customer và --item chỉ dùng với lệnh 'order create'.");
        }

        return result;
    }

    private static CliCommand ParseOrder(List<string> rest, string? customer, List<CreateOrderLine> items, bool json)
    {
        if (rest.Count == 0)
        {
            throw new CliUsageException("Thiếu lệnh con: dùng 'order create' hoặc 'order get <mã đơn>'.");
        }

        switch (rest[0].ToLowerInvariant())
        {
            case "create":
                if (rest.Count > 1) throw new CliUsageException($"Tham số thừa: {string.Join(' ', rest.Skip(1))}");
                if (customer is null) throw new CliUsageException("Thiếu --customer <tên khách hàng>.");
                if (items.Count == 0) throw new CliUsageException("Thiếu --item <mã>:<số lượng> (ít nhất một dòng hàng).");
                // Tên khách hàng rỗng vẫn gửi đi để Order API kiểm tra và trả 400 như khi nhập ở menu.
                return new CliCommand.CreateOrder(customer.Trim(), items, json);
            case "get":
                if (rest.Count != 2) throw new CliUsageException("Cần đúng một mã đơn: order get <mã đơn>.");
                if (!Guid.TryParse(rest[1], out var orderId))
                {
                    throw new CliUsageException($"Mã đơn không hợp lệ: '{rest[1]}' (cần dạng GUID, ví dụ 0193a1b2-0000-7000-8000-000000000000).");
                }

                return new CliCommand.GetOrder(orderId, json);
            default:
                throw new CliUsageException($"Lệnh con không hợp lệ: order {rest[0]}");
        }
    }

    /// <summary>Dòng hàng dạng &lt;mã&gt;:&lt;số lượng&gt;, mã sản phẩm được viết hoa (p001 -> P001).</summary>
    private static CreateOrderLine ParseItem(string value)
    {
        var parts = value.Split(':');
        if (parts.Length != 2 || parts[0].Trim().Length == 0 ||
            !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var quantity))
        {
            throw new CliUsageException($"Dòng hàng sai định dạng: '{value}' (cần <mã>:<số lượng>, ví dụ P001:2).");
        }

        // Số lượng <= 0 vẫn gửi đi để Order API kiểm tra và trả 400 liệt kê trường sai.
        return new CreateOrderLine(parts[0].Trim().ToUpperInvariant(), quantity);
    }

    private static string NextValue(IReadOnlyList<string> args, ref int i, string option)
    {
        if (i + 1 >= args.Count)
        {
            throw new CliUsageException($"Thiếu giá trị cho {option}.");
        }

        return args[++i];
    }

    private static CliCommand NoArguments(List<string> rest, string name, CliCommand command) =>
        rest.Count == 0 ? command : throw new CliUsageException($"Lệnh '{name}' không nhận tham số: {string.Join(' ', rest)}");
}
