#include "MyDbmsApi.h"
#include "Json.h"
#include "Indexes.h"
#include "EdfScheduler.h"

#include <algorithm>
#include <array>
#include <cmath>
#include <cctype>
#include <memory>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <limits>
#include <map>
#include <mutex>
#include <set>
#include <sstream>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>
#include <unordered_map>
#include <chrono>
#include <functional>
#include <iterator>
#include <optional>
#ifdef _WIN32
// Windows headers define min/max macros unless NOMINMAX is set. Those macros
// conflict with std::numeric_limits<T>::max() used by this translation unit.
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#include <fcntl.h>
#include <unistd.h>
#endif

namespace {
using mydbms::json::Value;
constexpr std::int64_t kFileHeaderSize = 128;
constexpr std::int32_t kPageSize = 4096;
constexpr std::int32_t kPageHeaderSize = 32;
constexpr std::int32_t kPayloadSize = kPageSize - kPageHeaderSize;
constexpr std::int32_t kFormatVersion = 2;
constexpr std::int32_t kCatalogPageId = 1;
constexpr std::int32_t kRecordFormat = 1;
constexpr std::uint16_t kSlotActive = 1;
constexpr std::uint8_t kPageDatabaseHeader = 1;
constexpr std::uint8_t kPageCatalog = 2;
constexpr std::uint8_t kPageTableData = 3;
constexpr char kMagic[] = "MYDBMS01";

thread_local std::string g_lastError;

struct Column {
    std::string name;
    int type{ 5 };
    bool nullable{ true };
    bool primaryKey{ false };
    int maxLength{ 0 };
};
struct IndexDefinition {
    std::string name;
    std::string columnName;
    int type{ 0 };
    bool unique{ false };
    bool primaryKey{ false };
};
struct TableSchema {
    int tableId{ 0 };
    std::string name;
    int firstDataPageId{ -1 };
    std::int64_t rowCount{ 0 };
    std::vector<Column> columns;
    std::vector<IndexDefinition> indexes;
};
struct Record {
    std::string id;
    std::map<std::string, Value> values;
};
struct Slot {
    bool active{ false };
    std::vector<std::uint8_t> data;
};
struct IndexRuntime {
    IndexDefinition definition;
    mydbms::indexing::BTreeIndex btree;
    mydbms::indexing::TTreeIndex ttree;
};
struct PhysicalLocation {
    int pageId{ -1 };
    int slotId{ -1 };
};
struct MvccVersion {
    std::uint64_t commitId{ 0 };
    bool deleted{ false };
    std::string recordJson;
};
struct PendingChange {
    std::string tableName;
    std::string recordId;
    bool deleted{ false };
    std::string recordJson;
};
struct Database {
    std::filesystem::path path;
    std::fstream file;
    std::mutex mutex;
    std::int64_t pageCount{ 0 };
    std::int64_t lastTransactionId{ 0 };
    int nextTableId{ 1 };
    std::vector<TableSchema> tables;
    std::string lastError;

    // mdb_benchmark_indexes is consumed through a two-call output-buffer API.
    // Keep the exact benchmark JSON between the size query and the data read:
    // the RT collector may append rows between those calls, but the result size
    // must remain stable and the timed search must not be executed twice.
    std::string pendingIndexBenchmarkJson;

    // Single-writer transaction context. The before-image journal is written
    // and flushed before any page is changed.
    bool transactionActive{ false };
    bool transactionExplicit{ false };
    bool transactionFailed{ false };
    std::uint64_t activeTransactionId{ 0 };
    std::uint64_t activeSnapshotId{ 0 };
    int isolationLevel{ 1 };
    std::vector<std::uint8_t> transactionBeforeImage;
    std::map<std::string, PendingChange> pendingChanges;

    // MVCC history is kept for the lifetime of the opened database handle.
    // Existing committed rows are loaded as the baseline snapshot on open.
    std::map<std::string, std::vector<MvccVersion>> mvccHistory;
    std::map<std::string, IndexRuntime> runtimeIndexes;
    std::map<std::string, PhysicalLocation> indexedRecordLocations;
    bool runtimeIndexesDirty{ true };
    mydbms::realtime::EdfScheduler scheduler;
    std::optional<mydbms::realtime::DispatchResult> pendingSchedulerDispatch;
    std::string lastRecoveryAction{ "none" };
};

void SetError(Database* db, const std::string& message) {
    g_lastError = message;
    if (db) db->lastError = message;
}
void ClearError(Database* db) {
    g_lastError.clear();
    if (db) db->lastError.clear();
}

std::string Lower(std::string value) {
    std::transform(value.begin(), value.end(), value.begin(), [](unsigned char ch) { return static_cast<char>(std::tolower(ch)); });
    return value;
}
bool EqualInsensitive(const std::string& a, const std::string& b) { return Lower(a) == Lower(b); }

const Value* Get(const Value& object, const std::string& key) { return object.get(key); }
std::string GetString(const Value& object, const std::string& key, const std::string& fallback = {}) {
    const Value* value = Get(object, key);
    return value ? value->asString(fallback) : fallback;
}
std::int64_t GetInt(const Value& object, const std::string& key, std::int64_t fallback = 0) {
    const Value* value = Get(object, key);
    return value ? value->asInt64(fallback) : fallback;
}
bool GetBool(const Value& object, const std::string& key, bool fallback = false) {
    const Value* value = Get(object, key);
    return value ? value->asBool(fallback) : fallback;
}

std::uint16_t ReadU16(const std::uint8_t* data, std::size_t offset) {
    return static_cast<std::uint16_t>(data[offset]) |
        static_cast<std::uint16_t>(static_cast<std::uint16_t>(data[offset + 1]) << 8);
}
std::uint32_t ReadU32(const std::uint8_t* data, std::size_t offset) {
    return static_cast<std::uint32_t>(data[offset]) |
        (static_cast<std::uint32_t>(data[offset + 1]) << 8) |
        (static_cast<std::uint32_t>(data[offset + 2]) << 16) |
        (static_cast<std::uint32_t>(data[offset + 3]) << 24);
}
std::uint64_t ReadU64(const std::uint8_t* data, std::size_t offset) {
    std::uint64_t value = 0;
    for (int i = 0; i < 8; ++i) value |= static_cast<std::uint64_t>(data[offset + i]) << (8 * i);
    return value;
}
void WriteU16(std::uint8_t* data, std::size_t offset, std::uint16_t value) {
    data[offset] = static_cast<std::uint8_t>(value & 0xFF);
    data[offset + 1] = static_cast<std::uint8_t>((value >> 8) & 0xFF);
}
void WriteU32(std::uint8_t* data, std::size_t offset, std::uint32_t value) {
    for (int i = 0; i < 4; ++i) data[offset + i] = static_cast<std::uint8_t>((value >> (8 * i)) & 0xFF);
}
void WriteU64(std::uint8_t* data, std::size_t offset, std::uint64_t value) {
    for (int i = 0; i < 8; ++i) data[offset + i] = static_cast<std::uint8_t>((value >> (8 * i)) & 0xFF);
}
void AppendU32(std::vector<std::uint8_t>& out, std::uint32_t value) {
    const auto at = out.size(); out.resize(at + 4); WriteU32(out.data(), at, value);
}
void AppendU64(std::vector<std::uint8_t>& out, std::uint64_t value) {
    const auto at = out.size(); out.resize(at + 8); WriteU64(out.data(), at, value);
}

std::filesystem::path MakePath(const char* utf8Path) {
    if (!utf8Path || !*utf8Path) throw std::invalid_argument("Не указан путь к файлу базы данных.");
    return std::filesystem::u8path(utf8Path);
}
std::int64_t PageOffset(int pageId) { return kFileHeaderSize + static_cast<std::int64_t>(pageId) * kPageSize; }

std::vector<std::uint8_t> MakePage(int pageId, std::uint8_t pageType) {
    std::vector<std::uint8_t> bytes(kPageSize, 0);
    WriteU32(bytes.data(), 0, static_cast<std::uint32_t>(pageId));
    bytes[4] = pageType;
    WriteU16(bytes.data(), 5, 0);
    WriteU64(bytes.data(), 8, 0); // Reserved: file-level before-image WAL does not use per-page LSNs.
    WriteU32(bytes.data(), 16, 0);
    WriteU32(bytes.data(), 20, kPayloadSize);
    return bytes;
}
void SetPagePayload(std::vector<std::uint8_t>& page, const std::vector<std::uint8_t>& payload) {
    if (page.size() != kPageSize || payload.size() > kPayloadSize)
        throw std::runtime_error("Размер данных не помещается на страницу БД.");
    std::fill(page.begin() + kPageHeaderSize, page.end(), 0);
    std::copy(payload.begin(), payload.end(), page.begin() + kPageHeaderSize);
    WriteU32(page.data(), 16, static_cast<std::uint32_t>(payload.size()));
    WriteU32(page.data(), 20, kPayloadSize);
}
std::vector<std::uint8_t> GetPagePayload(const std::vector<std::uint8_t>& page) {
    if (page.size() != kPageSize) throw std::runtime_error("Повреждённая страница: неверный размер.");
    const auto used = ReadU32(page.data(), 16);
    const auto payloadLength = ReadU32(page.data(), 20);
    if (payloadLength != kPayloadSize || used > payloadLength)
        throw std::runtime_error("Повреждённая страница: неверные размеры payload.");
    return std::vector<std::uint8_t>(page.begin() + kPageHeaderSize, page.begin() + kPageHeaderSize + used);
}

void WriteFileHeader(Database& db) {
    std::array<std::uint8_t, kFileHeaderSize> header{};
    std::memcpy(header.data(), kMagic, 8);
    WriteU32(header.data(), 8, kFormatVersion);
    WriteU32(header.data(), 12, kPageSize);
    WriteU64(header.data(), 16, static_cast<std::uint64_t>(db.pageCount));
    WriteU32(header.data(), 24, kCatalogPageId);
    WriteU64(header.data(), 28, static_cast<std::uint64_t>(db.lastTransactionId));
    db.file.seekp(0, std::ios::beg);
    db.file.write(reinterpret_cast<const char*>(header.data()), static_cast<std::streamsize>(header.size()));
    db.file.flush();
    if (!db.file) throw std::runtime_error("Не удалось записать заголовок файла БД.");
}
void Flush(Database& db) {
    db.file.flush();
    if (!db.file) throw std::runtime_error("Не удалось сбросить изменения в файл БД.");
}
void ReadExact(Database& db, std::int64_t offset, std::uint8_t* target, std::size_t size) {
    db.file.clear();
    db.file.seekg(offset, std::ios::beg);
    db.file.read(reinterpret_cast<char*>(target), static_cast<std::streamsize>(size));
    if (db.file.gcount() != static_cast<std::streamsize>(size))
        throw std::runtime_error("Неожиданный конец файла базы данных.");
}
void WriteExact(Database& db, std::int64_t offset, const std::uint8_t* source, std::size_t size) {
    db.file.clear();
    db.file.seekp(offset, std::ios::beg);
    db.file.write(reinterpret_cast<const char*>(source), static_cast<std::streamsize>(size));
    db.file.flush();
    if (!db.file) throw std::runtime_error("Не удалось записать страницу базы данных.");
}

std::vector<std::uint8_t> ReadPage(Database& db, int pageId) {
    if (pageId < 0 || pageId >= db.pageCount) throw std::runtime_error("Запрошена несуществующая страница БД.");
    std::vector<std::uint8_t> page(kPageSize);
    ReadExact(db, PageOffset(pageId), page.data(), page.size());
    if (ReadU32(page.data(), 0) != static_cast<std::uint32_t>(pageId))
        throw std::runtime_error("Несовпадение PageId в заголовке страницы.");
    if (ReadU32(page.data(), 20) != kPayloadSize)
        throw std::runtime_error("Неверный размер полезной области страницы.");
    const auto used = ReadU32(page.data(), 16);
    if (used > kPayloadSize) throw std::runtime_error("Поле UsedBytes страницы повреждено.");
    return page;
}
void WritePage(Database& db, const std::vector<std::uint8_t>& page) {
    if (page.size() != kPageSize) throw std::runtime_error("Неверный размер страницы для записи.");
    const auto pageId = static_cast<int>(ReadU32(page.data(), 0));
    if (pageId < 0 || pageId >= db.pageCount) throw std::runtime_error("PageId для записи находится вне файла.");
    WriteExact(db, PageOffset(pageId), page.data(), page.size());
}
int AllocatePage(Database& db, std::uint8_t pageType) {
    if (db.pageCount > (std::numeric_limits<int>::max)()) throw std::runtime_error("Достигнут предел количества страниц.");
    const int pageId = static_cast<int>(db.pageCount++);
    WriteFileHeader(db);
    auto page = MakePage(pageId, pageType);
    WritePage(db, page);
    return pageId;
}

Value ColumnToJson(const Column& column) {
    Value object = Value::Object();
    object.object["Name"] = Value::String(column.name);
    object.object["Type"] = Value::Number(static_cast<std::int64_t>(column.type));
    object.object["IsNullable"] = Value::Boolean(column.nullable);
    object.object["IsPrimaryKey"] = Value::Boolean(column.primaryKey);
    object.object["MaxLength"] = Value::Number(static_cast<std::int64_t>(column.maxLength));
    return object;
}
Value IndexToJson(const IndexDefinition& index) {
    Value object = Value::Object();
    object.object["Name"] = Value::String(index.name);
    object.object["ColumnName"] = Value::String(index.columnName);
    object.object["Type"] = Value::Number(static_cast<std::int64_t>(index.type));
    object.object["IsUnique"] = Value::Boolean(index.unique);
    object.object["IsPrimaryKey"] = Value::Boolean(index.primaryKey);
    return object;
}
Value TableToJson(const TableSchema& table) {
    Value object = Value::Object();
    object.object["TableId"] = Value::Number(static_cast<std::int64_t>(table.tableId));
    object.object["Name"] = Value::String(table.name);
    object.object["FirstDataPageId"] = Value::Number(static_cast<std::int64_t>(table.firstDataPageId));
    object.object["RowCount"] = Value::Number(table.rowCount);
    Value columns = Value::Array();
    for (const auto& column : table.columns) columns.array.push_back(ColumnToJson(column));
    object.object["Columns"] = std::move(columns);
    Value indexes = Value::Array();
    for (const auto& index : table.indexes) indexes.array.push_back(IndexToJson(index));
    object.object["Indexes"] = std::move(indexes);
    return object;
}
TableSchema TableFromJson(const Value& value) {
    TableSchema table;
    table.tableId = static_cast<int>(GetInt(value, "TableId", 0));
    table.name = GetString(value, "Name");
    table.firstDataPageId = static_cast<int>(GetInt(value, "FirstDataPageId", -1));
    table.rowCount = GetInt(value, "RowCount", 0);
    if (const Value* columns = Get(value, "Columns"); columns && columns->kind == Value::Kind::Array) {
        for (const auto& item : columns->array) {
            Column column;
            column.name = GetString(item, "Name");
            column.type = static_cast<int>(GetInt(item, "Type", 5));
            column.nullable = GetBool(item, "IsNullable", true);
            column.primaryKey = GetBool(item, "IsPrimaryKey", false);
            column.maxLength = static_cast<int>(GetInt(item, "MaxLength", 0));
            table.columns.push_back(std::move(column));
        }
    }
    if (const Value* indexes = Get(value, "Indexes"); indexes && indexes->kind == Value::Kind::Array) {
        for (const auto& item : indexes->array) {
            IndexDefinition index;
            index.name = GetString(item, "Name");
            index.columnName = GetString(item, "ColumnName");
            index.type = static_cast<int>(GetInt(item, "Type", 0));
            index.unique = GetBool(item, "IsUnique", false);
            index.primaryKey = GetBool(item, "IsPrimaryKey", false);
            table.indexes.push_back(std::move(index));
        }
    }
    return table;
}

void SaveCatalog(Database& db) {
    Value catalog = Value::Object();
    catalog.object["NextTableId"] = Value::Number(static_cast<std::int64_t>(db.nextTableId));
    Value tables = Value::Array();
    for (const auto& table : db.tables) tables.array.push_back(TableToJson(table));
    catalog.object["Tables"] = std::move(tables);
    const std::string json = mydbms::json::Stringify(catalog);
    if (json.size() > static_cast<std::size_t>(kPayloadSize))
        throw std::runtime_error("Каталог превысил размер одной страницы (4064 байта). В этой версии нет каталога-цепочки.");
    auto page = ReadPage(db, kCatalogPageId);
    page[4] = kPageCatalog;
    std::vector<std::uint8_t> bytes(json.begin(), json.end());
    SetPagePayload(page, bytes);
    WritePage(db, page);
}
void LoadCatalog(Database& db) {
    db.tables.clear();
    db.nextTableId = 1;
    const auto page = ReadPage(db, kCatalogPageId);
    if (page[4] != kPageCatalog) throw std::runtime_error("Страница каталога имеет неверный тип.");
    const auto payload = GetPagePayload(page);
    if (payload.empty()) return;
    const std::string text(payload.begin(), payload.end());
    const Value state = mydbms::json::Parse(text);
    db.nextTableId = static_cast<int>(GetInt(state, "NextTableId", 1));
    if (const Value* tables = Get(state, "Tables"); tables && tables->kind == Value::Kind::Array) {
        for (const auto& item : tables->array) db.tables.push_back(TableFromJson(item));
    }
}

TableSchema* FindTable(Database& db, const std::string& name) {
    for (auto& table : db.tables) if (EqualInsensitive(table.name, name)) return &table;
    return nullptr;
}
const Value* FindRecordValue(const Record& record, const std::string& name) {
    for (const auto& pair : record.values) if (EqualInsensitive(pair.first, name)) return &pair.second;
    return nullptr;
}

int HexDigit(char ch) {
    if (ch >= '0' && ch <= '9') return ch - '0';
    if (ch >= 'a' && ch <= 'f') return ch - 'a' + 10;
    if (ch >= 'A' && ch <= 'F') return ch - 'A' + 10;
    return -1;
}
std::vector<std::uint8_t> GuidToDotNetBytes(const std::string& guid) {
    std::string hex;
    for (char ch : guid) if (ch != '-') hex.push_back(ch);
    if (hex.size() != 32) throw std::runtime_error("Некорректный GUID записи.");
    std::array<std::uint8_t, 16> raw{};
    for (int i = 0; i < 16; ++i) {
        const int hi = HexDigit(hex[static_cast<std::size_t>(i * 2)]);
        const int lo = HexDigit(hex[static_cast<std::size_t>(i * 2 + 1)]);
        if (hi < 0 || lo < 0) throw std::runtime_error("Некорректный GUID записи.");
        raw[static_cast<std::size_t>(i)] = static_cast<std::uint8_t>((hi << 4) | lo);
    }
    return {
        raw[3], raw[2], raw[1], raw[0], raw[5], raw[4], raw[7], raw[6],
        raw[8], raw[9], raw[10], raw[11], raw[12], raw[13], raw[14], raw[15]
    };
}
std::string DotNetBytesToGuid(const std::uint8_t* data) {
    std::array<std::uint8_t, 16> b{
        data[3], data[2], data[1], data[0], data[5], data[4], data[7], data[6],
        data[8], data[9], data[10], data[11], data[12], data[13], data[14], data[15]
    };
    std::ostringstream stream;
    stream << std::hex << std::setfill('0');
    for (int i = 0; i < 16; ++i) {
        if (i == 4 || i == 6 || i == 8 || i == 10) stream << '-';
        stream << std::setw(2) << static_cast<unsigned int>(b[static_cast<std::size_t>(i)]);
    }
    return stream.str();
}

void RequireNumber(const Value& value, const std::string& columnName) {
    if (value.kind != Value::Kind::Number) throw std::runtime_error("Столбец '" + columnName + "' должен содержать число.");
}
void ValidateRecord(const TableSchema& schema, const Record& record) {
    if (record.id.empty()) throw std::runtime_error("У записи отсутствует идентификатор.");
    for (const auto& column : schema.columns) {
        const Value* value = FindRecordValue(record, column.name);
        if (!value || value->isNull()) {
            if (!column.nullable) throw std::runtime_error("Столбец '" + column.name + "' не может быть пустым.");
            continue;
        }
        switch (column.type) {
        case 1: case 2: case 3: RequireNumber(*value, column.name); break;
        case 4:
            if (value->kind != Value::Kind::Boolean) throw std::runtime_error("Столбец '" + column.name + "' должен иметь логический тип.");
            break;
        case 5:
            if (value->kind != Value::Kind::String) throw std::runtime_error("Столбец '" + column.name + "' должен содержать текст.");
            if (column.maxLength > 0) {
                // Match .NET string.Length: count UTF-16 code units, not UTF-8 bytes.
                std::size_t chars = 0;
                for (unsigned char ch : value->text) {
                    if ((ch & 0xC0) == 0x80) continue;
                    chars += (ch >= 0xF0) ? 2 : 1;
                }
                if (chars > static_cast<std::size_t>(column.maxLength))
                    throw std::runtime_error("Значение столбца '" + column.name + "' превышает MaxLength=" + std::to_string(column.maxLength) + ".");
            }
            break;
        case 6: RequireNumber(*value, column.name); break; // .NET DateTime ticks, UTC.
        case 7:
            if (value->kind != Value::Kind::String) throw std::runtime_error("Столбец '" + column.name + "' должен содержать GUID.");
            (void)GuidToDotNetBytes(value->text);
            break;
        default: throw std::runtime_error("Неизвестный тип столбца '" + column.name + "'.");
        }
    }
}

void WriteRecordValue(std::vector<std::uint8_t>& out, const Column& column, const Value* value) {
    if (!value || value->isNull()) { out.push_back(0); return; }
    out.push_back(1);
    switch (column.type) {
    case 1: {
        const auto v = static_cast<std::int32_t>(value->asInt64());
        AppendU32(out, static_cast<std::uint32_t>(v));
        break;
    }
    case 2: AppendU64(out, static_cast<std::uint64_t>(value->asInt64())); break;
    case 3: {
        const double d = value->asDouble();
        std::uint64_t bits{};
        std::memcpy(&bits, &d, sizeof(bits));
        AppendU64(out, bits);
        break;
    }
    case 4: out.push_back(value->asBool() ? 1 : 0); break;
    case 5: {
        const auto size = static_cast<std::int32_t>(value->text.size());
        AppendU32(out, static_cast<std::uint32_t>(size));
        out.insert(out.end(), value->text.begin(), value->text.end());
        break;
    }
    case 6: AppendU64(out, static_cast<std::uint64_t>(value->asInt64())); break;
    case 7: {
        const auto bytes = GuidToDotNetBytes(value->text);
        out.insert(out.end(), bytes.begin(), bytes.end());
        break;
    }
    default: throw std::runtime_error("Неподдерживаемый тип данных.");
    }
}

Record ParseRecordJson(const std::string& jsonText) {
    const Value root = mydbms::json::Parse(jsonText);
    Record record;
    record.id = GetString(root, "Id");
    const Value* values = Get(root, "Values");
    if (!values || values->kind != Value::Kind::Object) throw std::runtime_error("JSON записи должен содержать объект Values.");
    for (const auto& pair : values->object) record.values[pair.first] = pair.second;
    return record;
}
std::vector<std::uint8_t> SerializeRecord(const TableSchema& schema, const Record& record) {
    ValidateRecord(schema, record);
    auto guid = GuidToDotNetBytes(record.id);
    std::vector<std::uint8_t> bytes;
    bytes.reserve(32);
    AppendU32(bytes, kRecordFormat);
    bytes.insert(bytes.end(), guid.begin(), guid.end());
    AppendU32(bytes, static_cast<std::uint32_t>(schema.columns.size()));
    for (const auto& column : schema.columns)
        WriteRecordValue(bytes, column, FindRecordValue(record, column.name));
    if (bytes.size() + 12 + 6 > kPayloadSize)
        throw std::runtime_error("Запись слишком большая: она не помещается на одну страницу БД.");
    return bytes;
}

struct Cursor {
    const std::vector<std::uint8_t>& bytes;
    std::size_t position{ 0 };
    void Ensure(std::size_t count) const {
        if (position + count > bytes.size()) throw std::runtime_error("Повреждённая запись: неожиданный конец данных.");
    }
    std::uint8_t U8() { Ensure(1); return bytes[position++]; }
    std::uint32_t U32() { Ensure(4); const auto v = ReadU32(bytes.data(), position); position += 4; return v; }
    std::uint64_t U64() { Ensure(8); const auto v = ReadU64(bytes.data(), position); position += 8; return v; }
    std::string Text(std::size_t count) { Ensure(count); std::string s(bytes.begin() + static_cast<std::ptrdiff_t>(position), bytes.begin() + static_cast<std::ptrdiff_t>(position + count)); position += count; return s; }
};
Record DeserializeRecord(const TableSchema& schema, const std::vector<std::uint8_t>& bytes) {
    Cursor cursor{ bytes };
    const auto format = cursor.U32();
    if (format != kRecordFormat) throw std::runtime_error("Неподдерживаемый формат записи: " + std::to_string(format));
    cursor.Ensure(16);
    Record record;
    record.id = DotNetBytesToGuid(bytes.data() + cursor.position);
    cursor.position += 16;
    const auto count = cursor.U32();
    if (count != schema.columns.size()) throw std::runtime_error("Количество столбцов записи не совпадает со схемой таблицы.");
    for (const auto& column : schema.columns) {
        if (cursor.U8() == 0) { record.values[column.name] = Value::Null(); continue; }
        switch (column.type) {
        case 1: record.values[column.name] = Value::Number(static_cast<std::int64_t>(static_cast<std::int32_t>(cursor.U32()))); break;
        case 2: record.values[column.name] = Value::Number(static_cast<std::int64_t>(cursor.U64())); break;
        case 3: {
            const auto bits = cursor.U64(); double d{}; std::memcpy(&d, &bits, sizeof(d));
            record.values[column.name] = Value::Number(d); break;
        }
        case 4: record.values[column.name] = Value::Boolean(cursor.U8() != 0); break;
        case 5: {
            const auto length = cursor.U32();
            if (length > kPayloadSize) throw std::runtime_error("Неверная длина текстового поля в записи.");
            record.values[column.name] = Value::String(cursor.Text(length)); break;
        }
        case 6: record.values[column.name] = Value::Number(static_cast<std::int64_t>(cursor.U64())); break;
        case 7: {
            cursor.Ensure(16);
            record.values[column.name] = Value::String(DotNetBytesToGuid(bytes.data() + cursor.position));
            cursor.position += 16; break;
        }
        default: throw std::runtime_error("Неизвестный тип столбца при чтении записи.");
        }
    }
    return record;
}
Value RecordToJson(const Record& record) {
    Value object = Value::Object();
    object.object["Id"] = Value::String(record.id);
    Value values = Value::Object();
    for (const auto& pair : record.values) values.object[pair.first] = pair.second;
    object.object["Values"] = std::move(values);
    return object;
}

int ReadNextPageId(const std::vector<std::uint8_t>& page) {
    if (page[4] != kPageTableData) throw std::runtime_error("В цепочке таблицы обнаружена страница неверного типа.");
    if (ReadU32(page.data(), 16) != kPayloadSize) throw std::runtime_error("Страница таблицы не имеет ожидаемого slotted-page payload.");
    return static_cast<std::int32_t>(ReadU32(page.data(), kPageHeaderSize));
}
std::vector<int> EnumerateTablePages(Database& db, const TableSchema& table) {
    std::vector<int> result;
    std::set<int> visited;
    int current = table.firstDataPageId;
    while (current >= 0) {
        if (current >= db.pageCount) throw std::runtime_error("Цепочка страниц таблицы выходит за границы файла БД.");
        if (!visited.insert(current).second) throw std::runtime_error("Обнаружен цикл в цепочке страниц таблицы.");
        result.push_back(current);
        current = ReadNextPageId(ReadPage(db, current));
        if (result.size() > static_cast<std::size_t>(db.pageCount)) throw std::runtime_error("Некорректная цепочка страниц таблицы.");
    }
    return result;
}
std::vector<Slot> ReadSlots(const std::vector<std::uint8_t>& page) {
    if (page[4] != kPageTableData || ReadU32(page.data(), 16) != kPayloadSize)
        throw std::runtime_error("Страница таблицы не является корректной slotted page.");
    const auto* payload = page.data() + kPageHeaderSize;
    const std::uint16_t slotCount = ReadU16(payload, 4);
    const std::uint16_t activeCount = ReadU16(payload, 6);
    const std::uint16_t freeStart = ReadU16(payload, 8);
    const std::uint16_t freeEnd = ReadU16(payload, 10);
    const std::size_t expectedFreeEnd = static_cast<std::size_t>(kPayloadSize) - static_cast<std::size_t>(slotCount) * 6;
    if (freeStart < 12 || freeStart > freeEnd || freeEnd != expectedFreeEnd)
        throw std::runtime_error("Повреждён заголовок slotted page.");
    std::vector<Slot> slots;
    slots.reserve(slotCount);
    int actualActive = 0;
    for (std::uint16_t slotId = 0; slotId < slotCount; ++slotId) {
        const std::size_t pos = static_cast<std::size_t>(kPayloadSize) - (static_cast<std::size_t>(slotId) + 1) * 6;
        const auto offset = ReadU16(payload, pos);
        const auto length = ReadU16(payload, pos + 2);
        const auto flags = ReadU16(payload, pos + 4);
        const bool active = (flags & kSlotActive) != 0;
        Slot slot; slot.active = active;
        if (active) {
            if (length == 0 || offset < 12 || static_cast<std::size_t>(offset) + length > freeStart)
                throw std::runtime_error("Повреждён слот записи.");
            slot.data.assign(payload + offset, payload + offset + length);
            ++actualActive;
        }
        slots.push_back(std::move(slot));
    }
    if (actualActive != activeCount) throw std::runtime_error("Число активных слотов не совпадает с заголовком страницы.");
    return slots;
}
int ReadSlottedNextPage(const std::vector<std::uint8_t>& page) {
    return static_cast<std::int32_t>(ReadU32(page.data(), kPageHeaderSize));
}
bool BuildSlottedPayload(std::vector<std::uint8_t>& page, int nextPageId, const std::vector<Slot>& slots) {
    std::vector<std::uint8_t> payload(kPayloadSize, 0);
    const std::int64_t freeEnd64 = static_cast<std::int64_t>(kPayloadSize) - static_cast<std::int64_t>(slots.size()) * 6;
    if (freeEnd64 < 12) return false;
    std::size_t freeStart = 12;
    int activeCount = 0;
    WriteU32(payload.data(), 0, static_cast<std::uint32_t>(nextPageId));
    WriteU16(payload.data(), 4, static_cast<std::uint16_t>(slots.size()));
    for (std::size_t slotId = 0; slotId < slots.size(); ++slotId) {
        const auto& slot = slots[slotId];
        const std::size_t slotPosition = static_cast<std::size_t>(kPayloadSize) - (slotId + 1) * 6;
        if (!slot.active) continue;
        const std::size_t freeEnd = static_cast<std::size_t>(freeEnd64);
        if (slot.data.empty() || freeStart + slot.data.size() > freeEnd) return false;
        std::copy(slot.data.begin(), slot.data.end(), payload.begin() + static_cast<std::ptrdiff_t>(freeStart));
        WriteU16(payload.data(), slotPosition, static_cast<std::uint16_t>(freeStart));
        WriteU16(payload.data(), slotPosition + 2, static_cast<std::uint16_t>(slot.data.size()));
        WriteU16(payload.data(), slotPosition + 4, kSlotActive);
        freeStart += slot.data.size();
        ++activeCount;
    }
    WriteU16(payload.data(), 6, static_cast<std::uint16_t>(activeCount));
    WriteU16(payload.data(), 8, static_cast<std::uint16_t>(freeStart));
    WriteU16(payload.data(), 10, static_cast<std::uint16_t>(freeEnd64));
    SetPagePayload(page, payload);
    return true;
}
bool TryInsertIntoPage(Database& db, int pageId, const std::vector<std::uint8_t>& recordBytes, int& slotId) {
    auto page = ReadPage(db, pageId);
    auto slots = ReadSlots(page);
    auto it = std::find_if(slots.begin(), slots.end(), [](const Slot& slot) { return !slot.active; });
    if (it != slots.end()) {
        slotId = static_cast<int>(std::distance(slots.begin(), it));
        *it = Slot{ true, recordBytes };
    } else {
        slotId = static_cast<int>(slots.size());
        slots.push_back(Slot{ true, recordBytes });
    }
    if (!BuildSlottedPayload(page, ReadSlottedNextPage(ReadPage(db, pageId)), slots)) return false;
    WritePage(db, page);
    return true;
}
bool TryUpdateSlot(Database& db, int pageId, int targetSlot, const std::vector<std::uint8_t>& recordBytes) {
    auto page = ReadPage(db, pageId);
    auto slots = ReadSlots(page);
    if (targetSlot < 0 || static_cast<std::size_t>(targetSlot) >= slots.size() || !slots[static_cast<std::size_t>(targetSlot)].active) return false;
    slots[static_cast<std::size_t>(targetSlot)].data = recordBytes;
    if (!BuildSlottedPayload(page, ReadSlottedNextPage(page), slots)) return false;
    WritePage(db, page);
    return true;
}
bool DeleteSlot(Database& db, int pageId, int targetSlot) {
    auto page = ReadPage(db, pageId);
    auto slots = ReadSlots(page);
    if (targetSlot < 0 || static_cast<std::size_t>(targetSlot) >= slots.size() || !slots[static_cast<std::size_t>(targetSlot)].active) return false;
    slots[static_cast<std::size_t>(targetSlot)] = Slot{};
    if (!BuildSlottedPayload(page, ReadSlottedNextPage(page), slots)) throw std::runtime_error("Не удалось перестроить slotted page после удаления.");
    WritePage(db, page);
    return true;
}
int CreateDataPage(Database& db) {
    const int pageId = AllocatePage(db, kPageTableData);
    auto page = ReadPage(db, pageId);
    std::vector<std::uint8_t> payload(kPayloadSize, 0);
    WriteU32(payload.data(), 0, static_cast<std::uint32_t>(-1));
    WriteU16(payload.data(), 4, 0);
    WriteU16(payload.data(), 6, 0);
    WriteU16(payload.data(), 8, 12);
    WriteU16(payload.data(), 10, static_cast<std::uint16_t>(kPayloadSize));
    SetPagePayload(page, payload);
    WritePage(db, page);
    return pageId;
}
std::vector<Record> ScanRecords(Database& db, const TableSchema& table) {
    std::vector<Record> records;
    for (int pageId : EnumerateTablePages(db, table)) {
        const auto page = ReadPage(db, pageId);
        const auto slots = ReadSlots(page);
        for (const auto& slot : slots) if (slot.active) records.push_back(DeserializeRecord(table, slot.data));
    }
    return records;
}
struct RecordLocation { int pageId{-1}; int slotId{-1}; Record record; };
RecordLocation FindRecord(Database& db, const TableSchema& table, const std::string& recordId) {
    for (int pageId : EnumerateTablePages(db, table)) {
        const auto slots = ReadSlots(ReadPage(db, pageId));
        for (std::size_t i = 0; i < slots.size(); ++i) {
            if (!slots[i].active) continue;
            Record record = DeserializeRecord(table, slots[i].data);
            if (EqualInsensitive(record.id, recordId)) return { pageId, static_cast<int>(i), std::move(record) };
        }
    }
    return {};
}
std::string MakeIndexKey(const Value& value);

void EnsureUniquePrimaryKey(Database& db, const TableSchema& table, const Record& record, const std::string& ignoredId = {}) {
    for (const auto& column : table.columns) {
        if (!column.primaryKey) continue;
        const Value* candidate = FindRecordValue(record, column.name);
        if (!candidate || candidate->isNull()) throw std::runtime_error("Первичный ключ '" + column.name + "' не может быть пустым.");
        for (const auto& existing : ScanRecords(db, table)) {
            if (!ignoredId.empty() && EqualInsensitive(existing.id, ignoredId)) continue;
            const Value* oldValue = FindRecordValue(existing, column.name);
            if (oldValue && mydbms::json::Equals(*oldValue, *candidate))
                throw std::runtime_error("Значение первичного ключа '" + column.name + "' уже существует.");
        }
    }
}
void EnsureUniqueSecondaryIndexes(Database& db, const TableSchema& table, const Record& record, const std::string& ignoredId = {}) {
    for (const auto& index : table.indexes) {
        if (!index.unique || index.primaryKey) continue;
        const Value* candidate = FindRecordValue(record, index.columnName);
        if (!candidate || candidate->isNull()) continue;
        const std::string candidateKey = MakeIndexKey(*candidate);
        for (const auto& existing : ScanRecords(db, table)) {
            if (!ignoredId.empty() && EqualInsensitive(existing.id, ignoredId)) continue;
            const Value* oldValue = FindRecordValue(existing, index.columnName);
            if (oldValue && !oldValue->isNull() && MakeIndexKey(*oldValue) == candidateKey)
                throw std::runtime_error("Значение уникального индекса '" + index.columnName + "' уже существует.");
        }
    }
}

void InsertRecordCore(Database& db, TableSchema& table, const Record& record) {
    const auto bytes = SerializeRecord(table, record);
    const auto pages = EnumerateTablePages(db, table);
    for (int pageId : pages) {
        int slotId = -1;
        if (TryInsertIntoPage(db, pageId, bytes, slotId)) {
            ++table.rowCount;
            SaveCatalog(db);
            Flush(db);
            return;
        }
    }
    const int newPageId = CreateDataPage(db);
    int newSlot = -1;
    if (!TryInsertIntoPage(db, newPageId, bytes, newSlot)) throw std::runtime_error("Запись не помещается на пустую страницу.");
    if (pages.empty()) {
        table.firstDataPageId = newPageId;
    } else {
        auto lastPage = ReadPage(db, pages.back());
        auto lastSlots = ReadSlots(lastPage);
        if (!BuildSlottedPayload(lastPage, newPageId, lastSlots)) throw std::runtime_error("Не удалось обновить ссылку на следующую страницу таблицы.");
        WritePage(db, lastPage);
    }
    ++table.rowCount;
    SaveCatalog(db);
    Flush(db);
}

// ------------------------- Index Engine -------------------------
std::string RuntimeIndexKey(const std::string& tableName, const std::string& columnName, int indexType) {
    return Lower(tableName) + "|" + Lower(columnName) + "|" + std::to_string(indexType == 2 ? 2 : 1);
}
std::string MakeIndexKey(const Value& value) {
    switch (value.kind) {
    case Value::Kind::String: return "s:" + value.text;
    case Value::Kind::Boolean: return value.booleanValue ? "b:1" : "b:0";
    case Value::Kind::Number: return "n:" + mydbms::json::Stringify(value);
    case Value::Kind::Null: return "z:";
    default: return "j:" + mydbms::json::Stringify(value);
    }
}
std::string IndexedRecordKey(const std::string& tableName, const std::string& recordId) {
    return Lower(tableName) + "|" + Lower(recordId);
}
void RebuildRuntimeIndexes(Database& db) {
    db.runtimeIndexes.clear();
    db.indexedRecordLocations.clear();

    for (const auto& table : db.tables) {
        if (table.indexes.empty()) continue;
        for (const auto& definition : table.indexes) {
            IndexRuntime runtime;
            runtime.definition = definition;
            db.runtimeIndexes.emplace(
                RuntimeIndexKey(table.name, definition.columnName, definition.type), std::move(runtime));
        }

        for (const int pageId : EnumerateTablePages(db, table)) {
            const auto page = ReadPage(db, pageId);
            const auto slots = ReadSlots(page);
            for (std::size_t slotId = 0; slotId < slots.size(); ++slotId) {
                const auto& slot = slots[slotId];
                if (!slot.active) continue;
                const Record record = DeserializeRecord(table, slot.data);
                db.indexedRecordLocations[IndexedRecordKey(table.name, record.id)] =
                    PhysicalLocation{ pageId, static_cast<int>(slotId) };

                for (const auto& definition : table.indexes) {
                    const Value* value = FindRecordValue(record, definition.columnName);
                    if (!value || value->isNull()) continue;
                    auto runtime = db.runtimeIndexes.find(
                        RuntimeIndexKey(table.name, definition.columnName, definition.type));
                    if (runtime == db.runtimeIndexes.end()) continue;
                    const auto key = MakeIndexKey(*value);
                    if (definition.type == 2) runtime->second.ttree.Insert(key, record.id);
                    else runtime->second.btree.Insert(key, record.id);
                }
            }
        }
    }
    db.runtimeIndexesDirty = false;
}
void EnsureRuntimeIndexes(Database& db) {
    if (db.runtimeIndexesDirty) RebuildRuntimeIndexes(db);
}
IndexRuntime* FindRuntimeIndex(Database& db, const std::string& tableName, const std::string& columnName, int indexType = 0) {
    if (indexType == 1 || indexType == 2) {
        auto found = db.runtimeIndexes.find(RuntimeIndexKey(tableName, columnName, indexType));
        return found == db.runtimeIndexes.end() ? nullptr : &found->second;
    }
    auto btree = db.runtimeIndexes.find(RuntimeIndexKey(tableName, columnName, 1));
    if (btree != db.runtimeIndexes.end()) return &btree->second;
    auto ttree = db.runtimeIndexes.find(RuntimeIndexKey(tableName, columnName, 2));
    return ttree == db.runtimeIndexes.end() ? nullptr : &ttree->second;
}

// ------------------------- MVCC -------------------------
std::string MvccKey(const std::string& tableName, const std::string& recordId) {
    return Lower(tableName) + "|" + Lower(recordId);
}
void RegisterPendingChange(Database& db, const std::string& tableName, const std::string& recordId,
    bool deleted, const Record* record) {
    PendingChange change;
    change.tableName = tableName;
    change.recordId = recordId;
    change.deleted = deleted;
    if (record) change.recordJson = mydbms::json::Stringify(RecordToJson(*record));
    db.pendingChanges[MvccKey(tableName, recordId)] = std::move(change);
}
std::map<std::string, std::vector<MvccVersion>> BuildCommittedMvccHistory(
    const Database& db, std::uint64_t commitId) {
    // Build a replacement copy before the durable commit marker. If allocation
    // fails, the transaction is still uncommitted and can safely be rolled back.
    auto updated = db.mvccHistory;
    for (const auto& pair : db.pendingChanges) {
        const auto& change = pair.second;
        updated[pair.first].push_back(MvccVersion{ commitId, change.deleted, change.recordJson });
    }
    return updated;
}
void BuildMvccBaseline(Database& db) {
    db.mvccHistory.clear();
    for (const auto& table : db.tables) {
        for (const auto& record : ScanRecords(db, table)) {
            db.mvccHistory[MvccKey(table.name, record.id)].push_back(
                MvccVersion{ static_cast<std::uint64_t>(std::max<std::int64_t>(0, db.lastTransactionId)), false,
                    mydbms::json::Stringify(RecordToJson(record)) });
        }
    }
}

// ------------------------- WAL / Recovery -------------------------
constexpr char kWalMagic[] = "MYWAL001";
constexpr std::uint32_t kWalVersion = 1;
constexpr std::size_t kWalHeaderSize = 40;
std::filesystem::path WalPath(const Database& db) {
    auto result = db.path;
    result += std::filesystem::path(".wal");
    return result;
}
std::uint64_t HashBytes(const std::vector<std::uint8_t>& bytes) {
    std::uint64_t hash = 1469598103934665603ULL;
    for (std::uint8_t value : bytes) {
        hash ^= value;
        hash *= 1099511628211ULL;
    }
    return hash;
}
void SyncPath(const std::filesystem::path& path) {
#ifdef _WIN32
    HANDLE handle = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (handle == INVALID_HANDLE_VALUE) throw std::runtime_error("Не удалось открыть файл для синхронизации с диском.");
    const BOOL ok = FlushFileBuffers(handle);
    CloseHandle(handle);
    if (!ok) throw std::runtime_error("Не удалось синхронизировать файл с диском.");
#else
    const int fd = ::open(path.c_str(), O_RDONLY);
    if (fd < 0) throw std::runtime_error("Не удалось открыть файл для синхронизации с диском.");
    const int result = ::fsync(fd);
    ::close(fd);
    if (result != 0) throw std::runtime_error("Не удалось синхронизировать файл с диском.");
#endif
}
std::vector<std::uint8_t> ReadWholeFile(const std::filesystem::path& path) {
    std::ifstream input(path, std::ios::binary);
    if (!input) throw std::runtime_error("Не удалось прочитать файл для WAL.");
    input.seekg(0, std::ios::end);
    const auto length = input.tellg();
    if (length < 0) throw std::runtime_error("Не удалось определить размер файла для WAL.");
    input.seekg(0, std::ios::beg);
    std::vector<std::uint8_t> bytes(static_cast<std::size_t>(length));
    if (!bytes.empty()) input.read(reinterpret_cast<char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
    if (!input && !bytes.empty()) throw std::runtime_error("Не удалось полностью прочитать файл для WAL.");
    return bytes;
}
void WriteWholeFileDurable(const std::filesystem::path& path, const std::vector<std::uint8_t>& bytes) {
    {
        std::ofstream output(path, std::ios::binary | std::ios::trunc);
        if (!output) throw std::runtime_error("Не удалось создать файл журнала WAL.");
        if (!bytes.empty()) output.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
        output.flush();
        if (!output) throw std::runtime_error("Не удалось записать файл журнала WAL.");
    }
    SyncPath(path);
}
std::vector<std::uint8_t> MakeWalImage(std::uint32_t state, std::uint64_t transactionId,
    const std::vector<std::uint8_t>& beforeImage) {
    std::vector<std::uint8_t> bytes(kWalHeaderSize, 0);
    std::memcpy(bytes.data(), kWalMagic, 8);
    WriteU32(bytes.data(), 8, kWalVersion);
    WriteU32(bytes.data(), 12, state); // 0 = active/uncommitted, 1 = committed
    WriteU64(bytes.data(), 16, transactionId);
    WriteU64(bytes.data(), 24, static_cast<std::uint64_t>(beforeImage.size()));
    WriteU64(bytes.data(), 32, HashBytes(beforeImage));
    bytes.insert(bytes.end(), beforeImage.begin(), beforeImage.end());
    return bytes;
}
void AtomicReplaceFile(const std::filesystem::path& temporary, const std::filesystem::path& target) {
#ifdef _WIN32
    if (!MoveFileExW(temporary.c_str(), target.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
        throw std::runtime_error("Не удалось атомарно обновить WAL-файл.");
#else
    std::error_code error;
    std::filesystem::rename(temporary, target, error);
    if (error) throw std::runtime_error("Не удалось атомарно обновить WAL-файл: " + error.message());
    const auto directory = target.parent_path().empty() ? std::filesystem::path(".") : target.parent_path();
    const int fd = ::open(directory.c_str(), O_RDONLY | O_DIRECTORY);
    if (fd >= 0) { (void)::fsync(fd); ::close(fd); }
#endif
}
void WriteWal(Database& db, std::uint32_t state) {
    auto bytes = MakeWalImage(state, db.activeTransactionId, db.transactionBeforeImage);
    auto target = WalPath(db);
    auto temporary = target;
    temporary += std::filesystem::path(".tmp");
    WriteWholeFileDurable(temporary, bytes);
    AtomicReplaceFile(temporary, target);
}
void RemoveWal(Database& db) {
    std::error_code error;
    std::filesystem::remove(WalPath(db), error);
    auto temporary = WalPath(db);
    temporary += std::filesystem::path(".tmp");
    error.clear();
    std::filesystem::remove(temporary, error);
}
void RecoverWalFile(const std::filesystem::path& databasePath, std::string& action) {
    auto walPath = databasePath;
    walPath += std::filesystem::path(".wal");
    auto temporaryPath = walPath;
    temporaryPath += std::filesystem::path(".tmp");
    if (!std::filesystem::exists(walPath)) {
        std::error_code cleanupError;
        const bool removedTemporary = std::filesystem::remove(temporaryPath, cleanupError);
        action = removedTemporary ? "ignored_incomplete_wal_temp" : "none";
        return;
    }
    const auto wal = ReadWholeFile(walPath);
    if (wal.size() < kWalHeaderSize || std::memcmp(wal.data(), kWalMagic, 8) != 0)
        throw std::runtime_error("Файл WAL повреждён: неверная сигнатура или длина.");
    if (ReadU32(wal.data(), 8) != kWalVersion)
        throw std::runtime_error("Версия WAL не поддерживается.");
    const auto state = ReadU32(wal.data(), 12);
    const auto imageSize = ReadU64(wal.data(), 24);
    if (imageSize != wal.size() - kWalHeaderSize)
        throw std::runtime_error("Файл WAL повреждён: неверная длина before-image.");
    std::vector<std::uint8_t> before(wal.begin() + static_cast<std::ptrdiff_t>(kWalHeaderSize), wal.end());
    if (HashBytes(before) != ReadU64(wal.data(), 32))
        throw std::runtime_error("Файл WAL повреждён: контрольная сумма не совпадает.");
    if (state == 0) {
        WriteWholeFileDurable(databasePath, before);
        action = "recovered_undo";
    } else if (state == 1) {
        action = "recovered_committed";
    } else {
        throw std::runtime_error("Файл WAL содержит неизвестное состояние транзакции.");
    }
    std::error_code error;
    std::filesystem::remove(walPath, error);
    error.clear();
    std::filesystem::remove(temporaryPath, error);
}
void ReloadDatabaseMetadata(Database& db) {
    if (db.file.is_open()) db.file.close();
    db.file.open(db.path, std::ios::binary | std::ios::in | std::ios::out);
    if (!db.file) throw std::runtime_error("Не удалось повторно открыть файл после ROLLBACK.");
    std::array<std::uint8_t, kFileHeaderSize> header{};
    ReadExact(db, 0, header.data(), header.size());
    if (std::memcmp(header.data(), kMagic, 8) != 0) throw std::runtime_error("Файл БД повреждён после восстановления.");
    db.pageCount = static_cast<std::int64_t>(ReadU64(header.data(), 16));
    db.lastTransactionId = static_cast<std::int64_t>(ReadU64(header.data(), 28));
    LoadCatalog(db);
    RebuildRuntimeIndexes(db);
}
void BeginTransactionInternal(Database& db, bool explicitTransaction, int isolationLevel) {
    if (db.transactionActive) throw std::runtime_error("Транзакция уже активна. Сначала выполните COMMIT или ROLLBACK.");
    Flush(db);
    db.transactionBeforeImage = ReadWholeFile(db.path);
    db.activeTransactionId = static_cast<std::uint64_t>(std::max<std::int64_t>(0, db.lastTransactionId) + 1);
    db.activeSnapshotId = static_cast<std::uint64_t>(std::max<std::int64_t>(0, db.lastTransactionId));
    db.transactionExplicit = explicitTransaction;
    db.transactionFailed = false;
    db.isolationLevel = isolationLevel;
    db.pendingChanges.clear();
    WriteWal(db, 0); // WAL is durable before the first database page can be changed.
    db.transactionActive = true;
}
void CommitTransactionInternal(Database& db) {
    if (!db.transactionActive) throw std::runtime_error("Нет активной транзакции для COMMIT.");
    if (db.transactionFailed) throw std::runtime_error("Транзакция помечена как ошибочная. Выполните ROLLBACK.");

    // All potentially allocating MVCC work is prepared before the durable marker.
    auto committedMvccHistory = BuildCommittedMvccHistory(db, db.activeTransactionId);
    db.lastTransactionId = static_cast<std::int64_t>(db.activeTransactionId);
    WriteFileHeader(db);
    Flush(db);
    SyncPath(db.path);
    EnsureRuntimeIndexes(db);
    WriteWal(db, 1); // durable commit marker is written only after database pages.
    db.mvccHistory.swap(committedMvccHistory); // noexcept after the commit marker.
    db.pendingChanges.clear();
    RemoveWal(db);
    db.transactionActive = false;
    db.transactionExplicit = false;
    db.transactionFailed = false;
    db.activeTransactionId = 0;
    db.activeSnapshotId = 0;
    db.transactionBeforeImage.clear();
}
void RollbackTransactionInternal(Database& db) {
    if (!db.transactionActive) throw std::runtime_error("Нет активной транзакции для ROLLBACK.");
    WriteWholeFileDurable(db.path, db.transactionBeforeImage);
    ReloadDatabaseMetadata(db);
    db.pendingChanges.clear();
    db.transactionActive = false;
    db.transactionExplicit = false;
    db.transactionFailed = false;
    db.activeTransactionId = 0;
    db.activeSnapshotId = 0;
    db.transactionBeforeImage.clear();
    RemoveWal(db);
}
template<typename Action>
void ExecuteMutation(Database& db, Action&& action) {
    if (db.transactionActive && db.transactionFailed)
        throw std::runtime_error("Транзакция уже помечена как ошибочная. Выполните ROLLBACK.");
    const bool ownTransaction = !db.transactionActive;
    if (ownTransaction) BeginTransactionInternal(db, false, 1);
    try {
        action();
        db.runtimeIndexesDirty = true;
        if (ownTransaction) CommitTransactionInternal(db);
    } catch (...) {
        db.runtimeIndexesDirty = true;
        if (ownTransaction && db.transactionActive) {
            try { RollbackTransactionInternal(db); } catch (...) { /* Preserve original operation error. */ }
        } else if (db.transactionActive) {
            db.transactionFailed = true;
        }
        throw;
    }
}
std::vector<Record> ScanRecordsAtSnapshot(Database& db, const TableSchema& table, std::uint64_t snapshotId) {
    std::vector<Record> result;
    const std::string prefix = Lower(table.name) + "|";
    for (const auto& pair : db.mvccHistory) {
        if (pair.first.compare(0, prefix.size(), prefix) != 0) continue;
        const MvccVersion* visible = nullptr;
        for (const auto& version : pair.second) {
            if (version.commitId <= snapshotId && (!visible || version.commitId >= visible->commitId)) visible = &version;
        }
        if (visible && !visible->deleted) result.push_back(ParseRecordJson(visible->recordJson));
    }
    return result;
}
std::vector<Record> ScanRecordsWithOwnWrites(Database& db, const TableSchema& table, std::uint64_t snapshotId) {
    std::map<std::string, Record> visible;
    for (auto& record : ScanRecordsAtSnapshot(db, table, snapshotId)) visible[Lower(record.id)] = std::move(record);
    const std::string prefix = Lower(table.name) + "|";
    for (const auto& pair : db.pendingChanges) {
        if (pair.first.compare(0, prefix.size(), prefix) != 0) continue;
        const auto& change = pair.second;
        const std::string key = Lower(change.recordId);
        if (change.deleted) visible.erase(key);
        else visible[key] = ParseRecordJson(change.recordJson);
    }
    std::vector<Record> result;
    result.reserve(visible.size());
    for (auto& pair : visible) result.push_back(std::move(pair.second));
    return result;
}

Value BuildTableSummary(const TableSchema& table) {
    Value object = Value::Object();
    object.object["TableId"] = Value::Number(static_cast<std::int64_t>(table.tableId));
    object.object["Name"] = Value::String(table.name);
    object.object["RowCount"] = Value::Number(table.rowCount);
    object.object["FirstDataPageId"] = Value::Number(static_cast<std::int64_t>(table.firstDataPageId));
    object.object["ColumnCount"] = Value::Number(static_cast<std::int64_t>(table.columns.size()));
    return object;
}
int WriteOutput(const std::string& text, char* buffer, int capacity, int* required) {
    if (!required || capacity < 0) return MDB_INVALID_ARGUMENT;
    if (text.size() >= static_cast<std::size_t>((std::numeric_limits<int>::max)())) return MDB_INTERNAL_ERROR;
    *required = static_cast<int>(text.size() + 1);
    if (!buffer || capacity < *required) return MDB_BUFFER_TOO_SMALL;
    std::memcpy(buffer, text.data(), text.size());
    buffer[text.size()] = '\0';
    return MDB_OK;
}
int ClassifyException(const std::exception& ex) {
    const std::string message = ex.what();
    if (message.find("не найден") != std::string::npos || message.find("не существует") != std::string::npos) return MDB_NOT_FOUND;
    if (message.find("уже существует") != std::string::npos || message.find("уже") != std::string::npos) return MDB_ALREADY_EXISTS;
    if (message.find("не может") != std::string::npos || message.find("должен") != std::string::npos ||
        message.find("невер") != std::string::npos || message.find("слишком") != std::string::npos ||
        message.find("Некоррект") != std::string::npos || message.find("не помещается") != std::string::npos ||
        message.find("превышает") != std::string::npos || message.find("обязательно") != std::string::npos ||
        message.find("поддерживается") != std::string::npos)
        return MDB_VALIDATION_ERROR;
    if (message.find("Поврежд") != std::string::npos || message.find("поврежд") != std::string::npos ||
        message.find("формат") != std::string::npos || message.find("страниц") != std::string::npos ||
        message.find("page") != std::string::npos)
        return MDB_CORRUPT_FILE;
    return MDB_INTERNAL_ERROR;
}

} // namespace

extern "C" {

int MDB_CALL mdb_create(const char* path_utf8, MDB_HANDLE* out_database) {
    if (!out_database) { SetError(nullptr, "Не задан выходной дескриптор базы данных."); return MDB_INVALID_ARGUMENT; }
    *out_database = nullptr;
    try {
        auto db = std::make_unique<Database>();
        db->path = MakePath(path_utf8);
        const auto parent = db->path.parent_path();
        if (!parent.empty()) std::filesystem::create_directories(parent);
        auto oldWal = db->path;
        oldWal += std::filesystem::path(".wal");
        std::error_code sidecarError;
        std::filesystem::remove(oldWal, sidecarError);
        if (sidecarError) throw std::runtime_error("Не удалось удалить старый WAL при создании новой БД: " + sidecarError.message());
        auto oldWalTemporary = oldWal;
        oldWalTemporary += std::filesystem::path(".tmp");
        sidecarError.clear();
        std::filesystem::remove(oldWalTemporary, sidecarError);
        if (sidecarError) throw std::runtime_error("Не удалось удалить временный WAL при создании новой БД: " + sidecarError.message());
        db->file.open(db->path, std::ios::binary | std::ios::in | std::ios::out | std::ios::trunc);
        if (!db->file) throw std::runtime_error("Не удалось создать файл базы данных.");
        db->pageCount = 2;
        db->lastTransactionId = 0;
        WriteFileHeader(*db);
        WritePage(*db, MakePage(0, kPageDatabaseHeader));
        WritePage(*db, MakePage(1, kPageCatalog));
        Flush(*db);
        *out_database = db.release();
        ClearError(nullptr);
        return MDB_OK;
    } catch (const std::exception& ex) {
        SetError(nullptr, ex.what());
        return ClassifyException(ex);
    } catch (...) {
        SetError(nullptr, "Неизвестная ошибка при создании базы данных.");
        return MDB_INTERNAL_ERROR;
    }
}

int MDB_CALL mdb_open(const char* path_utf8, MDB_HANDLE* out_database) {
    if (!out_database) { SetError(nullptr, "Не задан выходной дескриптор базы данных."); return MDB_INVALID_ARGUMENT; }
    *out_database = nullptr;
    try {
        auto db = std::make_unique<Database>();
        db->path = MakePath(path_utf8);
        RecoverWalFile(db->path, db->lastRecoveryAction);
        db->file.open(db->path, std::ios::binary | std::ios::in | std::ios::out);
        if (!db->file) throw std::runtime_error("Файл базы данных не найден или недоступен.");
        std::array<std::uint8_t, kFileHeaderSize> header{};
        ReadExact(*db, 0, header.data(), header.size());
        if (std::memcmp(header.data(), kMagic, 8) != 0) throw std::runtime_error("Неизвестный формат файла БД: неверная сигнатура.");
        if (ReadU32(header.data(), 8) != kFormatVersion) throw std::runtime_error("Неподдерживаемая версия формата БД.");
        if (ReadU32(header.data(), 12) != kPageSize) throw std::runtime_error("Неподдерживаемый размер страницы БД.");
        db->pageCount = static_cast<std::int64_t>(ReadU64(header.data(), 16));
        db->lastTransactionId = static_cast<std::int64_t>(ReadU64(header.data(), 28));
        if (db->pageCount < 2) throw std::runtime_error("Повреждён файл БД: PageCount меньше двух.");
        const auto actualSize = std::filesystem::file_size(db->path);
        const auto expectedSize = static_cast<std::uint64_t>(kFileHeaderSize + db->pageCount * kPageSize);
        if (actualSize < expectedSize) throw std::runtime_error("Файл БД обрезан: размер меньше ожидаемого.");
        const auto headerPage = ReadPage(*db, 0);
        if (headerPage[4] != kPageDatabaseHeader) throw std::runtime_error("Страница 0 не является DatabaseHeader.");
        LoadCatalog(*db);
        RebuildRuntimeIndexes(*db);
        BuildMvccBaseline(*db);
        *out_database = db.release();
        ClearError(nullptr);
        return MDB_OK;
    } catch (const std::exception& ex) {
        SetError(nullptr, ex.what());
        return ClassifyException(ex);
    } catch (...) {
        SetError(nullptr, "Неизвестная ошибка при открытии базы данных.");
        return MDB_INTERNAL_ERROR;
    }
}

int MDB_CALL mdb_close(MDB_HANDLE database) {
    if (!database) return MDB_OK;
    auto* db = static_cast<Database*>(database);
    int status = MDB_OK;
    {
        std::lock_guard<std::mutex> guard(db->mutex);
        try {
            if (db->transactionActive) RollbackTransactionInternal(*db);
            Flush(*db);
        } catch (const std::exception& ex) {
            SetError(db, ex.what());
            status = MDB_IO_ERROR;
        }
        db->file.close();
    }
    delete db;
    if (status == MDB_OK) ClearError(nullptr);
    return status;
}

int MDB_CALL mdb_create_table(MDB_HANDLE database, const char* table_schema_json) {
    if (!database || !table_schema_json) { SetError(database ? static_cast<Database*>(database) : nullptr, "Для CREATE TABLE нужны база и схема таблицы."); return MDB_INVALID_ARGUMENT; }
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        ExecuteMutation(*db, [&]() {
            const Value input = mydbms::json::Parse(table_schema_json);
            const std::string name = GetString(input, "Name");
            if (name.empty()) throw std::runtime_error("Имя таблицы обязательно.");
            if (FindTable(*db, name)) throw std::runtime_error("Таблица '" + name + "' уже существует.");
            const Value* columnsValue = Get(input, "Columns");
            if (!columnsValue || columnsValue->kind != Value::Kind::Array || columnsValue->array.empty())
                throw std::runtime_error("В таблице должен быть хотя бы один столбец.");
            TableSchema table;
            table.tableId = db->nextTableId++;
            table.name = name;
            std::set<std::string> names;
            int primaryCount = 0;
            for (const auto& item : columnsValue->array) {
                Column column;
                column.name = GetString(item, "Name");
                column.type = static_cast<int>(GetInt(item, "Type", 5));
                column.nullable = GetBool(item, "IsNullable", true);
                column.primaryKey = GetBool(item, "IsPrimaryKey", false);
                column.maxLength = static_cast<int>(GetInt(item, "MaxLength", 0));
                if (column.name.empty()) throw std::runtime_error("Имя столбца не может быть пустым.");
                if (!names.insert(Lower(column.name)).second) throw std::runtime_error("Имена столбцов должны быть уникальными.");
                if (column.type < 1 || column.type > 7) throw std::runtime_error("Неизвестный тип столбца '" + column.name + "'.");
                if (column.maxLength < 0) throw std::runtime_error("MaxLength не может быть отрицательным.");
                if (column.primaryKey) { ++primaryCount; column.nullable = false; }
                table.columns.push_back(std::move(column));
            }
            if (primaryCount > 1) throw std::runtime_error("В этой версии поддерживается один столбец первичного ключа.");
            for (const auto& column : table.columns) if (column.primaryKey) {
                table.indexes.push_back(IndexDefinition{ "PK_" + table.name + "_" + column.name, column.name, 1, true, true });
            }
            db->tables.push_back(std::move(table));
            SaveCatalog(*db);
            Flush(*db);
        });
        ClearError(db);
        return MDB_OK;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Неизвестная ошибка при создании таблицы."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_list_tables(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        Value list = Value::Array();
        for (const auto& table : db->tables) list.array.push_back(BuildTableSummary(table));
        const int status = WriteOutput(mydbms::json::Stringify(list), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) ClearError(db);
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось получить список таблиц."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_get_table_schema(MDB_HANDLE database, const char* table_name_utf8, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database || !table_name_utf8) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        const auto* table = FindTable(*db, table_name_utf8);
        if (!table) throw std::runtime_error("Таблица '" + std::string(table_name_utf8) + "' не найдена.");
        const int status = WriteOutput(mydbms::json::Stringify(TableToJson(*table)), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) ClearError(db);
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось получить схему таблицы."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_scan_table(MDB_HANDLE database, const char* table_name_utf8, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database || !table_name_utf8) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        const auto* table = FindTable(*db, table_name_utf8);
        if (!table) throw std::runtime_error("Таблица '" + std::string(table_name_utf8) + "' не найдена.");
        Value rows = Value::Array();
        const auto records = db->transactionActive && db->isolationLevel >= 2
            ? ScanRecordsWithOwnWrites(*db, *table, db->activeSnapshotId)
            : ScanRecords(*db, *table);
        for (const auto& record : records) rows.array.push_back(RecordToJson(record));
        const int status = WriteOutput(mydbms::json::Stringify(rows), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) ClearError(db);
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось прочитать строки таблицы."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_insert_record(MDB_HANDLE database, const char* table_name_utf8, const char* record_json) {
    if (!database || !table_name_utf8 || !record_json) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        ExecuteMutation(*db, [&]() {
            auto* table = FindTable(*db, table_name_utf8);
            if (!table) throw std::runtime_error("Таблица '" + std::string(table_name_utf8) + "' не найдена.");
            const Record record = ParseRecordJson(record_json);
            if (FindRecord(*db, *table, record.id).pageId >= 0) throw std::runtime_error("Запись с таким GUID уже существует.");
            ValidateRecord(*table, record);
            EnsureUniquePrimaryKey(*db, *table, record);
            EnsureUniqueSecondaryIndexes(*db, *table, record);
            InsertRecordCore(*db, *table, record);
            RegisterPendingChange(*db, table->name, record.id, false, &record);
        });
        ClearError(db);
        return MDB_OK;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Неизвестная ошибка при добавлении записи."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_update_record(MDB_HANDLE database, const char* table_name_utf8, const char* record_id_utf8, const char* values_json) {
    if (!database || !table_name_utf8 || !record_id_utf8 || !values_json) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        ExecuteMutation(*db, [&]() {
            auto* table = FindTable(*db, table_name_utf8);
            if (!table) throw std::runtime_error("Таблица '" + std::string(table_name_utf8) + "' не найдена.");
            const auto location = FindRecord(*db, *table, record_id_utf8);
            if (location.pageId < 0) throw std::runtime_error("Запись '" + std::string(record_id_utf8) + "' не найдена.");
            const Value valuesJson = mydbms::json::Parse(values_json);
            if (valuesJson.kind != Value::Kind::Object) throw std::runtime_error("Новые значения должны быть JSON-объектом.");
            Record replacement = location.record;
            replacement.values.clear();
            for (const auto& pair : valuesJson.object) replacement.values[pair.first] = pair.second;
            ValidateRecord(*table, replacement);
            EnsureUniquePrimaryKey(*db, *table, replacement, location.record.id);
            EnsureUniqueSecondaryIndexes(*db, *table, replacement, location.record.id);
            const auto bytes = SerializeRecord(*table, replacement);
            if (TryUpdateSlot(*db, location.pageId, location.slotId, bytes)) {
                RegisterPendingChange(*db, table->name, replacement.id, false, &replacement);
                Flush(*db);
                return;
            }
            // A longer value is moved to another page; the old slot is freed only after insertion.
            for (int pageId : EnumerateTablePages(*db, *table)) {
                if (pageId == location.pageId) continue;
                int newSlot = -1;
                if (TryInsertIntoPage(*db, pageId, bytes, newSlot)) {
                    DeleteSlot(*db, location.pageId, location.slotId);
                    RegisterPendingChange(*db, table->name, replacement.id, false, &replacement);
                    Flush(*db);
                    return;
                }
            }
            const auto pages = EnumerateTablePages(*db, *table);
            const int newPageId = CreateDataPage(*db);
            int newSlot = -1;
            if (!TryInsertIntoPage(*db, newPageId, bytes, newSlot)) throw std::runtime_error("Обновлённая запись не помещается на пустую страницу.");
            if (!pages.empty()) {
                auto lastPage = ReadPage(*db, pages.back());
                auto lastSlots = ReadSlots(lastPage);
                if (!BuildSlottedPayload(lastPage, newPageId, lastSlots)) throw std::runtime_error("Не удалось добавить страницу в цепочку таблицы.");
                WritePage(*db, lastPage);
            } else {
                table->firstDataPageId = newPageId;
            }
            DeleteSlot(*db, location.pageId, location.slotId);
            SaveCatalog(*db);
            RegisterPendingChange(*db, table->name, replacement.id, false, &replacement);
            Flush(*db);
        });
        ClearError(db);
        return MDB_OK;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Неизвестная ошибка при обновлении записи."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_delete_record(MDB_HANDLE database, const char* table_name_utf8, const char* record_id_utf8) {
    if (!database || !table_name_utf8 || !record_id_utf8) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        ExecuteMutation(*db, [&]() {
            auto* table = FindTable(*db, table_name_utf8);
            if (!table) throw std::runtime_error("Таблица '" + std::string(table_name_utf8) + "' не найдена.");
            const auto location = FindRecord(*db, *table, record_id_utf8);
            if (location.pageId < 0) throw std::runtime_error("Запись '" + std::string(record_id_utf8) + "' не найдена.");
            if (!DeleteSlot(*db, location.pageId, location.slotId)) throw std::runtime_error("Не удалось удалить слот записи.");
            table->rowCount = std::max<std::int64_t>(0, table->rowCount - 1);
            SaveCatalog(*db);
            RegisterPendingChange(*db, table->name, location.record.id, true, nullptr);
            Flush(*db);
        });
        ClearError(db);
        return MDB_OK;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Неизвестная ошибка при удалении записи."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_begin(MDB_HANDLE database, int isolation_level) {
    if (!database) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        if (isolation_level < 0 || isolation_level > 3) throw std::runtime_error("Недопустимый уровень изоляции.");
        BeginTransactionInternal(*db, true, isolation_level);
        ClearError(db);
        return MDB_OK;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось начать транзакцию."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_commit(MDB_HANDLE database) {
    if (!database) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        CommitTransactionInternal(*db);
        ClearError(db);
        return MDB_OK;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось выполнить COMMIT."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_rollback(MDB_HANDLE database) {
    if (!database) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        RollbackTransactionInternal(*db);
        ClearError(db);
        return MDB_OK;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось выполнить ROLLBACK."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_get_transaction_state(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        Value state = Value::Object();
        state.object["Active"] = Value::Boolean(db->transactionActive);
        state.object["Explicit"] = Value::Boolean(db->transactionExplicit);
        state.object["Failed"] = Value::Boolean(db->transactionFailed);
        state.object["TransactionId"] = Value::Number(static_cast<std::int64_t>(db->activeTransactionId));
        state.object["LastCommittedTransactionId"] = Value::Number(db->lastTransactionId);
        state.object["SnapshotId"] = Value::Number(static_cast<std::int64_t>(db->activeSnapshotId));
        state.object["IsolationLevel"] = Value::Number(static_cast<std::int64_t>(db->isolationLevel));
        state.object["IsolationName"] = Value::String(db->isolationLevel == 0 ? "READ UNCOMMITTED" :
            db->isolationLevel == 1 ? "READ COMMITTED" : db->isolationLevel == 2 ? "REPEATABLE READ" : "SERIALIZABLE");
        const int status = WriteOutput(mydbms::json::Stringify(state), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) ClearError(db);
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось получить состояние транзакции."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_create_index(MDB_HANDLE database, const char* table_name_utf8,
    const char* column_name_utf8, int index_type, int unique_index) {
    if (!database || !table_name_utf8 || !column_name_utf8) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        ExecuteMutation(*db, [&]() {
            if (index_type != 1 && index_type != 2)
                throw std::runtime_error("Тип индекса должен быть 1 (B-Tree) или 2 (T-Tree).");
            auto* table = FindTable(*db, table_name_utf8);
            if (!table) throw std::runtime_error("Таблица '" + std::string(table_name_utf8) + "' не найдена.");
            const auto column = std::find_if(table->columns.begin(), table->columns.end(), [&](const Column& c) {
                return EqualInsensitive(c.name, column_name_utf8);
            });
            if (column == table->columns.end()) throw std::runtime_error("Столбец '" + std::string(column_name_utf8) + "' не найден.");
            if (std::any_of(table->indexes.begin(), table->indexes.end(), [&](const IndexDefinition& existing) {
                return EqualInsensitive(existing.columnName, column->name) && (existing.type == 2 ? 2 : 1) == index_type;
            })) throw std::runtime_error("Индекс этого типа для столбца уже существует.");
            if (unique_index) {
                std::set<std::string> seen;
                for (const auto& record : ScanRecords(*db, *table)) {
                    const Value* value = FindRecordValue(record, column->name);
                    if (!value || value->isNull()) continue;
                    if (!seen.insert(MakeIndexKey(*value)).second)
                        throw std::runtime_error("Невозможно создать уникальный индекс: обнаружены повторяющиеся значения.");
                }
            }
            IndexDefinition definition;
            definition.name = "IX_" + table->name + "_" + column->name + (index_type == 2 ? "_TTREE" : "_BTREE");
            definition.columnName = column->name;
            definition.type = index_type;
            definition.unique = unique_index != 0;
            definition.primaryKey = false;
            table->indexes.push_back(std::move(definition));
            SaveCatalog(*db);
            Flush(*db);
        });
        ClearError(db);
        return MDB_OK;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось создать индекс."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_index_lookup(MDB_HANDLE database, const char* table_name_utf8,
    const char* column_name_utf8, int index_type, const char* value_json, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database || !table_name_utf8 || !column_name_utf8 || !value_json || (index_type != 1 && index_type != 2)) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        auto* table = FindTable(*db, table_name_utf8);
        if (!table) throw std::runtime_error("Таблица не найдена.");
        const Value keyValue = mydbms::json::Parse(value_json);
        EnsureRuntimeIndexes(*db); // includes uncommitted changes owned by this single-writer handle.
        auto* index = FindRuntimeIndex(*db, table->name, column_name_utf8, index_type);
        if (!index) throw std::runtime_error("Для выбранного столбца индекс не создан.");
        const std::string key = MakeIndexKey(keyValue);
        const auto ids = index->definition.type == 2 ? index->ttree.Search(key) : index->btree.Search(key);
        Value rows = Value::Array();
        for (const auto& id : ids) {
            const auto location = db->indexedRecordLocations.find(IndexedRecordKey(table->name, id));
            if (location == db->indexedRecordLocations.end()) continue;
            const auto slots = ReadSlots(ReadPage(*db, location->second.pageId));
            if (location->second.slotId < 0 || static_cast<std::size_t>(location->second.slotId) >= slots.size()) continue;
            const auto& slot = slots[static_cast<std::size_t>(location->second.slotId)];
            if (!slot.active) continue;
            rows.array.push_back(RecordToJson(DeserializeRecord(*table, slot.data)));
        }
        const int status = WriteOutput(mydbms::json::Stringify(rows), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) ClearError(db);
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось выполнить индексный поиск."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_list_indexes(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        EnsureRuntimeIndexes(*db);
        Value list = Value::Array();
        for (const auto& table : db->tables) {
            for (const auto& definition : table.indexes) {
                Value item = Value::Object();
                item.object["TableName"] = Value::String(table.name);
                item.object["Name"] = Value::String(definition.name);
                item.object["ColumnName"] = Value::String(definition.columnName);
                item.object["Type"] = Value::String(definition.type == 2 ? "T-Tree" : "B-Tree");
                item.object["IsUnique"] = Value::Boolean(definition.unique);
                auto* runtime = FindRuntimeIndex(*db, table.name, definition.columnName, definition.type == 2 ? 2 : 1);
                const auto keyCount = runtime ? (definition.type == 2 ? runtime->ttree.KeyCount() : runtime->btree.KeyCount()) : 0;
                item.object["KeyCount"] = Value::Number(static_cast<std::int64_t>(keyCount));
                list.array.push_back(std::move(item));
            }
        }
        const int status = WriteOutput(mydbms::json::Stringify(list), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) ClearError(db);
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось получить список индексов."); return MDB_INTERNAL_ERROR; }
}


int MDB_CALL mdb_benchmark_indexes(MDB_HANDLE database, const char* table_name_utf8,
    const char* column_name_utf8, const char* value_json, int iterations,
    char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database || !table_name_utf8 || !column_name_utf8 || !value_json ||
        iterations < 1 || iterations > 1000000)
        return MDB_INVALID_ARGUMENT;

    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);

        // The second call in the managed two-pass output protocol must copy the
        // exact result generated by the first (size-query) call. Do not rescan
        // the live RT table or rerun the benchmark here: new samples may have
        // arrived and would make the required JSON buffer larger than reported.
        if (buffer && !db->pendingIndexBenchmarkJson.empty()) {
            const int cachedStatus = WriteOutput(
                db->pendingIndexBenchmarkJson, buffer, capacity_bytes, required_bytes);
            if (cachedStatus == MDB_OK) {
                db->pendingIndexBenchmarkJson.clear();
                ClearError(db);
            }
            return cachedStatus;
        }

        // A null/zero-capacity call starts a new benchmark request. Discard any
        // abandoned prior result before building the new immutable response.
        if (!buffer || capacity_bytes == 0)
            db->pendingIndexBenchmarkJson.clear();

        auto* table = FindTable(*db, table_name_utf8);
        if (!table) throw std::runtime_error("Таблица не найдена.");

        const auto column = std::find_if(table->columns.begin(), table->columns.end(), [&](const Column& c) {
            return EqualInsensitive(c.name, column_name_utf8);
        });
        if (column == table->columns.end())
            throw std::runtime_error("Столбец '" + std::string(column_name_utf8) + "' не найден.");

        const Value keyValue = mydbms::json::Parse(value_json);

        // The main grid displays CPU/RAM as whole numbers and timestamps to seconds.
        // Normalize only the temporary benchmark keys to that same display precision,
        // so a visible value such as RamUsedMb=6968 also finds stored values like 6968.42.
        auto normalizeBenchmarkValue = [&](const Value& value) -> Value {
            if (value.kind != Value::Kind::Number) return value;
            const std::string normalizedColumn = Lower(column->name);
            if (normalizedColumn == "cpuloadpercent" || normalizedColumn == "ramusedmb")
                return Value::Number(std::nearbyint(value.asDouble()));
            if (normalizedColumn == "timestamputc") {
                constexpr std::int64_t ticksPerSecond = 10'000'000;
                const std::int64_t ticks = value.asInt64();
                return Value::Number((ticks / ticksPerSecond) * ticksPerSecond);
            }
            return value;
        };
        const std::string key = MakeIndexKey(normalizeBenchmarkValue(keyValue));

        // The benchmark builds two TEMPORARY in-memory trees from the same table scan.
        // It deliberately does not add definitions to table->indexes or save the catalog.
        const auto records = ScanRecords(*db, *table);
        mydbms::indexing::BTreeIndex btree;
        mydbms::indexing::TTreeIndex ttree;
        std::size_t indexedRows = 0;

        for (const auto& record : records) {
            const Value* value = FindRecordValue(record, column->name);
            if (!value || value->isNull()) continue;
            const std::string indexKey = MakeIndexKey(normalizeBenchmarkValue(*value));
            btree.Insert(indexKey, record.id);
            ttree.Insert(indexKey, record.id);
            ++indexedRows;
        }

        const auto btreeMatches = btree.Search(key);
        const auto ttreeMatches = ttree.Search(key);

        // Warm both structures. In particular, this causes T-Tree to build its
        // balanced node layout before timed Search calls begin.
        constexpr int warmup = 100;
        for (int i = 0; i < warmup; ++i) {
            (void)btree.Search(key);
            (void)ttree.Search(key);
        }

        struct BenchmarkStats {
            std::int64_t minNs{ std::numeric_limits<std::int64_t>::max() };
            std::int64_t maxNs{ 0 };
            long double totalNs{ 0 };
            std::size_t foundTotal{ 0 };
        };
        BenchmarkStats bStats;
        BenchmarkStats tStats;

        auto measureOne = [&](bool useBTree, BenchmarkStats& stats) {
            using Clock = std::chrono::steady_clock;
            const auto started = Clock::now();
            const auto ids = useBTree ? btree.Search(key) : ttree.Search(key);
            const auto elapsed = std::chrono::duration_cast<std::chrono::nanoseconds>(
                Clock::now() - started).count();
            stats.minNs = std::min(stats.minNs, elapsed);
            stats.maxNs = std::max(stats.maxNs, elapsed);
            stats.totalNs += static_cast<long double>(elapsed);
            stats.foundTotal += ids.size();
        };

        // Alternate the order so one structure is not always measured first.
        // This reduces (but does not eliminate) bias from clock drift and CPU load.
        for (int i = 0; i < iterations; ++i) {
            if ((i & 1) == 0) {
                measureOne(true, bStats);
                measureOne(false, tStats);
            } else {
                measureOne(false, tStats);
                measureOne(true, bStats);
            }
        }

        auto toJson = [&](const BenchmarkStats& stats) {
            Value result = Value::Object();
            result.object["Iterations"] = Value::Number(static_cast<std::int64_t>(iterations));
            result.object["AverageNs"] = Value::Number(static_cast<double>(stats.totalNs / iterations));
            result.object["MinNs"] = Value::Number(stats.minNs);
            result.object["MaxNs"] = Value::Number(stats.maxNs);
            result.object["FoundPerRun"] = Value::Number(static_cast<double>(stats.foundTotal) / iterations);
            return result;
        };

        Value result = Value::Object();
        result.object["TableName"] = Value::String(table->name);
        result.object["ColumnName"] = Value::String(column->name);
        result.object["Iterations"] = Value::Number(static_cast<std::int64_t>(iterations));
        result.object["RecordCount"] = Value::Number(static_cast<std::int64_t>(records.size()));
        result.object["IndexedRowCount"] = Value::Number(static_cast<std::int64_t>(indexedRows));
        result.object["DistinctKeyCount"] = Value::Number(static_cast<std::int64_t>(btree.KeyCount()));

        Value btreeIds = Value::Array();
        for (const auto& id : btreeMatches)
            btreeIds.array.push_back(Value::String(id));
        Value ttreeIds = Value::Array();
        for (const auto& id : ttreeMatches)
            ttreeIds.array.push_back(Value::String(id));

        result.object["BTreeRecordIds"] = std::move(btreeIds);
        result.object["TTreeRecordIds"] = std::move(ttreeIds);
        result.object["BTree"] = toJson(bStats);
        result.object["TTree"] = toJson(tStats);

        const std::string outputJson = mydbms::json::Stringify(result);
        // If this is the sizing call, retain the result until the caller copies
        // it. This keeps both the dataset and measurements identical across the
        // two calls, even while the RT monitor continues collecting samples.
        if (!buffer || capacity_bytes == 0)
            db->pendingIndexBenchmarkJson = outputJson;

        const int status = WriteOutput(outputJson, buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) {
            db->pendingIndexBenchmarkJson.clear();
            ClearError(db);
        }
        else if (status == MDB_BUFFER_TOO_SMALL) {
            // Preserve a direct-call result too, so a caller can retry with a
            // larger buffer without paying for a second benchmark execution.
            db->pendingIndexBenchmarkJson = outputJson;
        }
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось выполнить сравнение B-Tree и T-Tree."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_get_snapshot_id(MDB_HANDLE database, std::uint64_t* snapshot_id) {
    if (!database || !snapshot_id) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    std::lock_guard<std::mutex> guard(db->mutex);
    *snapshot_id = static_cast<std::uint64_t>(std::max<std::int64_t>(0, db->lastTransactionId));
    ClearError(db);
    return MDB_OK;
}

int MDB_CALL mdb_scan_table_snapshot(MDB_HANDLE database, const char* table_name_utf8,
    std::uint64_t snapshot_id, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database || !table_name_utf8) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        const auto* table = FindTable(*db, table_name_utf8);
        if (!table) throw std::runtime_error("Таблица не найдена.");
        if (snapshot_id > static_cast<std::uint64_t>(std::max<std::int64_t>(0, db->lastTransactionId)))
            throw std::runtime_error("Snapshot ID находится в будущем.");
        const auto records = ScanRecordsAtSnapshot(*db, *table, snapshot_id);
        Value rows = Value::Array();
        for (const auto& record : records) rows.array.push_back(RecordToJson(record));
        const int status = WriteOutput(mydbms::json::Stringify(rows), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) ClearError(db);
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось прочитать MVCC snapshot."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_scheduler_submit(MDB_HANDLE database, const char* task_id_utf8,
    std::int64_t deadline_unix_ms, int priority, std::int64_t estimated_execution_ms) {
    if (!database || !task_id_utf8 || !*task_id_utf8 || deadline_unix_ms <= 0 || estimated_execution_ms < 0)
        return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        db->scheduler.Submit(mydbms::realtime::ScheduledTask{ task_id_utf8, deadline_unix_ms, priority, estimated_execution_ms, 0 });
        ClearError(db);
        return MDB_OK;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось добавить задачу в EDF очередь."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_scheduler_dispatch_next(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        if (!db->pendingSchedulerDispatch.has_value()) {
            mydbms::realtime::DispatchResult result;
            if (!db->scheduler.DispatchNext(result)) throw std::runtime_error("Очередь EDF пуста.");
            db->pendingSchedulerDispatch = result;
        }
        const auto& result = *db->pendingSchedulerDispatch;
        Value item = Value::Object();
        item.object["TaskId"] = Value::String(result.task.id);
        item.object["DeadlineUnixMs"] = Value::Number(result.task.deadlineUnixMs);
        item.object["Priority"] = Value::Number(static_cast<std::int64_t>(result.task.priority));
        item.object["EstimatedExecutionMs"] = Value::Number(result.task.estimatedExecutionMs);
        item.object["StartedUnixMs"] = Value::Number(result.startedUnixMs);
        item.object["FinishedUnixMs"] = Value::Number(result.finishedUnixMs);
        item.object["LatenessMs"] = Value::Number(result.latenessMs);
        item.object["DeadlineMet"] = Value::Boolean(result.deadlineMet);
        const int status = WriteOutput(mydbms::json::Stringify(item), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) {
            db->pendingSchedulerDispatch.reset();
            ClearError(db);
        }
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось выполнить диспетчеризацию EDF."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_scheduler_get_stats(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        Value stats = Value::Object();
        stats.object["QueueSize"] = Value::Number(static_cast<std::int64_t>(db->scheduler.QueueSize()));
        stats.object["Submitted"] = Value::Number(static_cast<std::int64_t>(db->scheduler.Submitted()));
        stats.object["Completed"] = Value::Number(static_cast<std::int64_t>(db->scheduler.Completed()));
        stats.object["DeadlineMisses"] = Value::Number(static_cast<std::int64_t>(db->scheduler.Missed()));
        stats.object["MaximumLatenessMs"] = Value::Number(db->scheduler.MaxLatenessMs());
        stats.object["AverageLatenessMs"] = Value::Number(db->scheduler.AverageLatenessMs());
        const int status = WriteOutput(mydbms::json::Stringify(stats), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) ClearError(db);
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось получить статистику EDF."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_get_diagnostics(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes) {
    if (!database) return MDB_INVALID_ARGUMENT;
    auto* db = static_cast<Database*>(database);
    try {
        std::lock_guard<std::mutex> guard(db->mutex);
        std::int64_t rows = 0;
        for (const auto& table : db->tables) rows += table.rowCount;
        std::int64_t dataPages = 0;
        for (std::int64_t id = 0; id < db->pageCount; ++id) {
            const auto page = ReadPage(*db, static_cast<int>(id));
            if (page[4] == kPageTableData) ++dataPages;
        }
        Value diagnostics = Value::Object();
        diagnostics.object["PageCount"] = Value::Number(db->pageCount);
        diagnostics.object["TableCount"] = Value::Number(static_cast<std::int64_t>(db->tables.size()));
        diagnostics.object["RowCount"] = Value::Number(rows);
        diagnostics.object["DataPageCount"] = Value::Number(dataPages);
        diagnostics.object["DatabaseBytes"] = Value::Number(static_cast<std::int64_t>(std::filesystem::file_size(db->path)));
        diagnostics.object["FormatVersion"] = Value::Number(static_cast<std::int64_t>(kFormatVersion));
        diagnostics.object["PageSize"] = Value::Number(static_cast<std::int64_t>(kPageSize));
        diagnostics.object["LastTransactionId"] = Value::Number(db->lastTransactionId);
        diagnostics.object["TransactionActive"] = Value::Boolean(db->transactionActive);
        diagnostics.object["TransactionExplicit"] = Value::Boolean(db->transactionExplicit);
        diagnostics.object["TransactionFailed"] = Value::Boolean(db->transactionFailed);
        diagnostics.object["ActiveTransactionId"] = Value::Number(static_cast<std::int64_t>(db->activeTransactionId));
        diagnostics.object["IsolationLevel"] = Value::Number(static_cast<std::int64_t>(db->isolationLevel));
        diagnostics.object["IndexCount"] = Value::Number(static_cast<std::int64_t>(db->runtimeIndexes.size()));
        std::size_t mvccVersions = 0;
        for (const auto& pair : db->mvccHistory) mvccVersions += pair.second.size();
        diagnostics.object["MvccVersionCount"] = Value::Number(static_cast<std::int64_t>(mvccVersions));
        diagnostics.object["SnapshotId"] = Value::Number(db->lastTransactionId);
        diagnostics.object["SchedulerQueueCount"] = Value::Number(static_cast<std::int64_t>(db->scheduler.QueueSize()));
        diagnostics.object["SchedulerSubmitted"] = Value::Number(static_cast<std::int64_t>(db->scheduler.Submitted()));
        diagnostics.object["SchedulerCompleted"] = Value::Number(static_cast<std::int64_t>(db->scheduler.Completed()));
        diagnostics.object["SchedulerDeadlineMisses"] = Value::Number(static_cast<std::int64_t>(db->scheduler.Missed()));
        diagnostics.object["SchedulerMaxLatenessMs"] = Value::Number(db->scheduler.MaxLatenessMs());
        diagnostics.object["LastRecoveryAction"] = Value::String(db->lastRecoveryAction);
        const int status = WriteOutput(mydbms::json::Stringify(diagnostics), buffer, capacity_bytes, required_bytes);
        if (status == MDB_OK) ClearError(db);
        return status;
    } catch (const std::exception& ex) { SetError(db, ex.what()); return ClassifyException(ex); }
    catch (...) { SetError(db, "Не удалось собрать диагностику базы данных."); return MDB_INTERNAL_ERROR; }
}

int MDB_CALL mdb_get_last_error(MDB_HANDLE database, char* buffer, int capacity_bytes, int* required_bytes) {
    const auto* db = static_cast<Database*>(database);
    const std::string message = db ? db->lastError : g_lastError;
    return WriteOutput(message, buffer, capacity_bytes, required_bytes);
}

} // extern "C"
