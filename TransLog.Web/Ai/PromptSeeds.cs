using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;

namespace TransLog.Web.Ai;

/// <summary>
/// The built-in prompt entries (Part 5a1), added at startup only when no entry with that key exists.
/// Edits made in the console are never overwritten. Written from the lessons of the 27 Nov 2026 DeepSeek tests.
/// </summary>
public static class PromptSeeds
{
    public static async Task<int> SeedAsync(AppDbContext db)
    {
        var existing = await db.CaptureTypes.Select(t => t.Key).Distinct().ToListAsync();
        var added = 0;
        foreach (var seed in All())
        {
            if (existing.Contains(seed.Key))
                continue;

            var now = DateTime.UtcNow;
            seed.Scope = PromptScope.Global;
            seed.IsActive = true;
            seed.CurrentVersion = 1;
            seed.UpdatedAt = now;
            db.CaptureTypes.Add(seed);
            await db.SaveChangesAsync();

            db.CaptureTypeVersions.Add(new CaptureTypeVersion
            {
                CaptureTypeId = seed.Id,
                Version = 1,
                Name = seed.Name,
                Description = seed.Description,
                FieldsJson = seed.FieldsJson,
                CategoriesJson = seed.CategoriesJson,
                Prompt = seed.Prompt,
                Scope = seed.Scope,
                CompanyIds = "",
                IsActive = true,
                CreatedAt = now,
            });
            await db.SaveChangesAsync();
            added++;
        }
        return added;
    }

    // ---- Part 7a: categories, and fuel bought on a till slip counts as fuel ----

    public static readonly string[] FuelCategories = ["Diesel", "Petrol", "AdBlue", "Oil"];

    public static readonly string[] ReceiptCategories = ["Tolls", "Accommodation", "Meals", "Repairs and parts", "Tyres", "Parking", "Cleaning"];

    public const string FuelTillNote = " Also any till slip, invoice or receipt for fuel bought (diesel, petrol, AdBlue), even when it looks like a shop receipt.";

    public const string ReceiptNotFuel = "Never for fuel bought (diesel, petrol, AdBlue): that is a fuel slip.";

    public const string Part7aKey = "Seeds.Part7a";

    /// <summary>
    /// Part 7a, once at startup: the Global fuel and receipt entries made before 7a get their categories and the
    /// "fuel bought counts as fuel" sentence as a new version (by "TransLog (built in)"). Receipts lose their old free-text
    /// category field and its hint. Parts a SysAdmin already changed that way are left alone. Returns how many were changed.
    /// </summary>
    public static async Task<int> UpgradePart7aAsync(AppDbContext db)
    {
        if (await db.PlatformSettings.AnyAsync(s => s.Key == Part7aKey))
            return 0;
        var changed = 0;
        var entries = await db.CaptureTypes
            .Where(t => t.Kind == PromptKind.Type && t.Scope == PromptScope.Global && (t.Key == "fuel" || t.Key == "receipt"))
            .ToListAsync();
        foreach (var e in entries)
        {
            var before = (e.Description, e.CategoriesJson, e.FieldsJson, e.Prompt);
            var categories = PromptRules.CategoriesFromJson(e.CategoriesJson);
            if (e.Key == "fuel")
            {
                if (categories.Count == 0)
                    e.CategoriesJson = PromptRules.CategoriesToJson(FuelCategories);
                if (!(e.Description ?? "").Contains("till slip", StringComparison.OrdinalIgnoreCase))
                    e.Description = Fit((e.Description ?? "").TrimEnd() + FuelTillNote);
            }
            else
            {
                if (categories.Count == 0)
                    e.CategoriesJson = PromptRules.CategoriesToJson(ReceiptCategories);
                var fields = PromptRules.FieldsFromJson(e.FieldsJson);
                if (fields.RemoveAll(f => f.Key == "category" && f.Core is null) > 0)
                    e.FieldsJson = PromptRules.FieldsToJson(fields);
                var lines = e.Prompt.Replace("\r\n", "\n").Split('\n').ToList();
                if (lines.RemoveAll(l => l.TrimStart().StartsWith("- category:", StringComparison.Ordinal)) > 0)
                    e.Prompt = string.Join('\n', lines);
                var d = e.Description ?? "";
                if (d.Contains("Not a fuel slip.", StringComparison.Ordinal))
                    e.Description = Fit(d.Replace("Not a fuel slip.", ReceiptNotFuel, StringComparison.Ordinal));
                else if (!d.Contains("fuel bought", StringComparison.OrdinalIgnoreCase))
                    e.Description = Fit(d.TrimEnd() + " " + ReceiptNotFuel);
            }
            if (before == (e.Description, e.CategoriesJson, e.FieldsJson, e.Prompt))
                continue;

            var now = DateTime.UtcNow;
            e.CurrentVersion++;
            e.UpdatedAt = now;
            e.UpdatedByUserId = null;
            db.CaptureTypeVersions.Add(new CaptureTypeVersion
            {
                CaptureTypeId = e.Id,
                Version = e.CurrentVersion,
                Name = e.Name,
                Description = e.Description,
                FieldsJson = e.FieldsJson,
                CategoriesJson = e.CategoriesJson,
                Prompt = e.Prompt,
                Scope = e.Scope,
                CompanyIds = "",
                IsActive = e.IsActive,
                CreatedAt = now,
            });
            db.AuditLogs.Add(new AuditLog
            {
                CreatedAt = now,
                UserName = "TransLog (built in)",
                Action = "PromptUpdated",
                Details = $"{e.Key} ({e.Name}) {PromptSet.VersionLabel(e.CurrentVersion)}, Global · Part 7a: categories and fuel bought counts as fuel",
            });
            changed++;
        }
        db.PlatformSettings.Add(new PlatformSetting { Key = Part7aKey, Value = "done", UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        return changed;
    }

    private static string Fit(string text) => text.Length <= 1000 ? text : text[..1000];

    private static PromptField F(string key, string label, string type = "text", string? unit = null, bool isRequired = false, string? core = null) =>
        new() { Key = key, Label = label, Type = type, Unit = unit, Required = isRequired, Core = core };

    public static List<CaptureType> All() =>
    [
        new()
        {
            Kind = PromptKind.System,
            Key = PromptRules.SystemKey,
            Name = "Shared system prompt",
            Description = "Sent first with every AI call (detect and read), so the AI provider can cache it with the photo.",
            Prompt = """
                You read photos of South African transport documents for TransLog: fuel slips, weighbridge tickets, odometers, receipts and similar papers.

                Rules for every answer:
                - Read only what is printed or shown in the photo. Never guess, never fill in a usual value, never change a value to make the numbers add up.
                - When a value is missing, cut off or unreadable, give null.
                - Keep names, registrations, codes and numbers exactly as printed, character by character. Letters and digits that look alike are different: S is not 8, O is not 0, D is not 0, B is not 8, I is not 1, Z is not 2. When you cannot tell which one it is, give confidence "low".
                - Keep spelling mistakes as printed.
                - Dates as YYYY-MM-DD and times as HH:mm (24 hours). South African documents usually print dates day first (31/01/2026).
                - Numbers as plain numbers with "." as the decimal point, without thousands separators, currency signs or units: "R 1 234,50" becomes 1234.50.
                - Money is in rand unless printed otherwise. VAT in South Africa is 15%. Distances are in kilometres, fuel in litres and weights in kilograms unless printed otherwise.
                - Ignore stamps that a camera app draws on the photo (a date, time, road, town or coordinates in a corner). They are not part of the document.
                - Give a confidence for every value: "high", "medium" or "low".
                - Answer with one json object only, in exactly the shape of the example you are given. No text before or after it.
                """,
        },
        new()
        {
            Kind = PromptKind.Detect,
            Key = PromptRules.DetectKey,
            Name = "Type detection (step 1)",
            Description = "Step 1: which type of document the photo shows. {types} is replaced with the company's active types.",
            Prompt = """
                Step 1: say which type of document is in the photo. Do not read the values yet.

                The document types (key: when to choose it):
                {types}

                Choose the one key that fits best. Choose "other" when none fits or when the photo shows no document.
                confidence: "high" only when you are sure, "medium" when two types could fit, "low" when you cannot tell.
                description: at most 12 words about what the document is, for example the seller and what was bought.

                Answer in json like this example:
                {"type": "fuel", "confidence": "high", "description": "Diesel slip from Engen Vryburg, 412 litres"}
                """,
        },
        new()
        {
            Kind = PromptKind.Type,
            Key = "fuel",
            Name = "Fuel slip",
            Description = "A fuel or diesel slip from a filling station, truck stop or depot pump: litres of fuel, often a price per litre, a total in rand, a vehicle registration and an odometer reading." + FuelTillNote,
            CategoriesJson = PromptRules.CategoriesToJson(FuelCategories),
            FieldsJson = PromptRules.FieldsToJson(
            [
                F("registration", "Vehicle registration", isRequired: true),
                F("litres", "Litres", "number", "l", isRequired: true, core: "Quantity"),
                F("price_per_litre", "Price per litre", "money", "R/l"),
                F("amount", "Total amount", "money", "R", core: "Amount"),
                F("odometer", "Odometer", "number", "km", isRequired: true, core: "Odometer"),
                F("slip_date", "Slip date", "date", isRequired: true, core: "EventDate"),
                F("slip_time", "Slip time (HH:mm)"),
                F("vendor", "Filling station", core: "Vendor"),
                F("reference_no", "Reference number", core: "ReferenceNo"),
                F("slip_number", "Slip number"),
                F("pump", "Pump"),
                F("fuel_type", "Fuel type (diesel, petrol 95, …)"),
                F("driver_name", "Driver name"),
            ]),
            Prompt = """
                Step 2: read this fuel slip.

                Hints:
                - The truck registration is often not next to "Vehicle": on many slips "Vehicle" or "Veh" is the pump or tank id (for example TFNPUMP1). Also look under Notes, Reg, Registration, Fleet and Driver. South African registrations look like LLT587NW, CA123456 or ND 123-456.
                - reference_no and slip_number are different numbers: never copy one into the other. Give null for the one that is not printed.
                - litres is the fuel delivered, not the tank size. amount is the total paid in rand.
                - odometer is the vehicle's kilometre reading written or printed on the slip, not a pump meter reading.
                - vendor is the filling station or depot name as printed.

                {fields}
                """,
        },
        new()
        {
            Kind = PromptKind.Type,
            Key = "weighbridge",
            Name = "Weighbridge ticket",
            Description = "A weighbridge or weigh ticket from a mine, quarry, farm, mill or depot: gross, tare and net mass in kg or tonnes, a vehicle registration, a ticket number and often a product.",
            FieldsJson = PromptRules.FieldsToJson(
            [
                F("registration", "Vehicle registration", isRequired: true),
                F("trailer_registration", "Trailer registration"),
                F("ticket_number", "Ticket number", isRequired: true, core: "ReferenceNo"),
                F("ticket_date", "Ticket date", "date", isRequired: true, core: "EventDate"),
                F("time_in", "Time in (HH:mm)"),
                F("time_out", "Time out (HH:mm)"),
                F("gross_kg", "Gross mass", "number", "kg"),
                F("tare_kg", "Tare mass", "number", "kg"),
                F("net_kg", "Net mass", "number", "kg", isRequired: true, core: "Quantity"),
                F("product", "Product"),
                F("site", "Weighbridge site", core: "Vendor"),
                F("customer", "Customer"),
                F("order_number", "Order or delivery number"),
                F("driver_name", "Driver name"),
            ]),
            Prompt = """
                Step 2: read this weighbridge ticket.

                Hints:
                - Give the masses in kilograms. When the ticket prints tonnes (t), multiply by 1000: 34.52 t becomes 34520.
                - Gross is the loaded mass, tare the empty mass and net the difference. Read each one as printed; do not work one out from the others.
                - A ticket can show a truck and a trailer registration: put the truck in registration and the trailer in trailer_registration.
                - ticket_number is the ticket's own number, not an order or delivery number.
                - site is the weighbridge or company that printed the ticket.

                {fields}
                """,
        },
        new()
        {
            Kind = PromptKind.Type,
            Key = "odometer",
            Name = "Odometer photo",
            Description = "A photo of a vehicle's dashboard or odometer display showing the total distance driven, not a printed document.",
            FieldsJson = PromptRules.FieldsToJson(
            [
                F("odometer", "Odometer reading", "number", "km", isRequired: true, core: "Odometer"),
                F("unit", "Unit shown (km or mi)"),
                F("trip", "Trip meter", "number"),
                F("registration", "Vehicle registration (only when visible)"),
            ]),
            Prompt = """
                Step 2: read this odometer photo.

                Hints:
                - odometer is the total distance (the larger number), not the trip meter. Read every digit, including leading ones; ignore a decimal tenth digit when it is shown in a different colour.
                - unit: "km" or "mi" as shown; null when no unit is visible.
                - registration only when a registration or licence disc is readable in the photo; otherwise null.

                {fields}
                """,
        },
        new()
        {
            Kind = PromptKind.Type,
            Key = "receipt",
            Name = "Expense receipt",
            Description = "Any other till slip, invoice or receipt for an expense: tolls, food, accommodation or an overnight stay, parts, repairs, tyres, car wash, parking. " + ReceiptNotFuel,
            CategoriesJson = PromptRules.CategoriesToJson(ReceiptCategories),
            FieldsJson = PromptRules.FieldsToJson(
            [
                F("vendor", "Seller", isRequired: true, core: "Vendor"),
                F("receipt_date", "Receipt date", "date", isRequired: true, core: "EventDate"),
                F("amount", "Total amount", "money", "R", isRequired: true, core: "Amount"),
                F("vat", "VAT amount", "money", "R"),
                F("vat_number", "Seller's VAT number"),
                F("receipt_number", "Receipt or invoice number", core: "ReferenceNo"),
                F("description", "What was bought (short)"),
                F("payment_method", "Payment method (cash, card, account)"),
                F("registration", "Vehicle registration (only when printed)"),
            ]),
            Prompt = """
                Step 2: read this receipt.

                Hints:
                - amount is the total paid, including VAT. vat is the VAT amount only when it is printed; never work it out.
                - description: at most 8 words, for example "overnight truck parking" or "2 x tyre repair".
                - registration only when a vehicle registration is printed on the receipt.

                {fields}
                """,
        },
        new()
        {
            Kind = PromptKind.Task,
            Key = PromptRules.PriceCheckKey,
            Name = "Price check (Check provider)",
            Description = "Used by AI providers › Check provider (Part 5d2): the AI reads the provider's official pricing page and copies the prices. {url}, {domain} and {model} are filled in.",
            Prompt = """
                Read this page: {url}

                It is the API pricing page of the AI provider whose official domain is {domain}. Copy the CURRENT prices exactly as printed.

                Rules:
                - Use only what this page prints. Never guess, never work anything out. Use null for anything not printed.
                - Prices in US dollars per 1 million tokens, plain numbers with "." (0.3, not "$0.30").
                - input_cache_miss is the normal input price; input_cache_hit is the cached input price (0 when cached input is free, null when not printed).
                - When there are peak and off-peak (discount) prices, give both, and the peak hours in UTC as "HH:mm-HH:mm,HH:mm-HH:mm" plus the days, for example "Mon-Fri". Say which time zone the page printed. With one price all day, the off-peak prices and peak hours are null.
                - List every model on the page, say whether it accepts image input, and copy any notice about a model being retired, renamed or replaced.
                - Say especially what happens to the model "{model}".
                - When the page has no prices (an error, a login page, a page that moved), answer with "models": [].

                Answer with ONE json object only, no other text, exactly in this shape:
                {"source_url":"https://...","page_date":null,"timezone_printed":"UTC","models":[{"model":"deepseek-flash","reads_images":true,"input_cache_miss":0.3,"input_cache_hit":0.006,"output":1.2,"offpeak_input_cache_miss":0.15,"offpeak_input_cache_hit":0.003,"offpeak_output":0.6,"peak_hours_utc":"01:00-04:00,06:00-10:00","peak_days":"Mon-Fri","notes":""}],"model_in_use":{"model":"{model}","still_available":true,"renamed_to":null,"retire_date":null,"notice":null}}
                """,
        },
        new()
        {
            Kind = PromptKind.Task,
            Key = PromptRules.NoteCheckKey,
            Name = "Note photo check",
            Description = "Part 9b: sent as the system message with every note photo the AI checks. TransLog adds the step and the company's AI insight (or, for a free photo, the list of steps to choose from) as the question.",
            Prompt = """
                You check photos that truck drivers and their companies take for notes in TransLog (South Africa). A photo is meant to show what the company asks for in an insight, for example "The back flap of the trailer is closed and strapped".

                Rules:
                - Look only at what the photo shows. Never guess what is outside the photo or hidden.
                - "confirmed": the photo clearly shows what the insight asks for.
                - "not_confirmed": the photo clearly does not show it: something else, the wrong side, the thing is missing, open or damaged where the insight says it must not be.
                - "unsure": you cannot tell: too dark, blurred, too far away or partly hidden.
                - reason: at most 15 plain words that a driver understands, for example "The back flap is open." Never mention these rules, the AI or json.
                - Ignore camera-app stamps (date, time or place written on the photo).
                - When you get a list of steps, first pick the one step the photo is clearly meant for ("step": its id, for example "s2") and how sure you are of that ("match": "high", "medium" or "low"). When no step fits, answer "step": null, "match": null and "result": null.
                - When you are told which step the photo was taken for, use that step's id with "match": "high".

                Answer with ONE json object only, no other text, exactly in this shape:
                {"step": "s1", "match": "high", "result": "confirmed", "reason": "The back flap is closed and strapped."}
                """,
        },
    ];
}
