import Foundation
import os
import VelaCore

public enum APIError: LocalizedError, Sendable {
    case invalidURL(String)
    case transport(URLError)
    case http(status: Int, body: String?)
    case decoding(String)
    case unauthorized
    /// 登录接口返回 401：用户名或密码错误。与会话失效区分，避免误导用户。
    case invalidCredentials

    public var errorDescription: String? {
        switch self {
        case .invalidURL(let raw):
            "无效的服务器地址：\(raw)"
        case .transport(let error):
            error.localizedDescription
        case .http(let status, let body):
            Self.httpMessage(status: status, body: body)
        case .decoding(let detail):
            "无法解析服务器响应：\(detail)"
        case .unauthorized:
            "登录已失效，请重新登录"
        case .invalidCredentials:
            "用户名或密码错误"
        }
    }

    /// 常见于长耗时元数据刮削被客户端或反向代理断开 socket（服务端通常仍在后台继续执行）。
    public var isConnectionTimeoutOrDrop: Bool {
        guard case .transport(let error) = self else { return false }
        return error.code == .timedOut || error.code == .networkConnectionLost
    }

    /// 服务器的错误正文通常是一句可读原因（例如 Emby 的「账号已被禁用」），截取后附在提示里。
    private static func httpMessage(status: Int, body: String?) -> String {
        let base = status == 403 ? "服务器拒绝访问（HTTP 403）" : "服务器返回错误（HTTP \(status)）"
        let detail = body?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        guard !detail.isEmpty, !detail.hasPrefix("<"), detail.count <= 200 else { return base }
        return base + "：" + detail
    }
}

/// 发往服务器的请求描述。路径相对于服务器 base URL（含 `/emby` 前缀时也只写其后的部分）。
public struct APIRequest: Sendable {
    public enum Method: String, Sendable { case get = "GET", post = "POST", delete = "DELETE" }

    public var method: Method
    public var path: String
    public var query: [URLQueryItem]
    public var body: Data?
    public var timeout: TimeInterval
    /// 传输失败时是否通知多线路路由触发重探测；长耗时刮削/写盘请求设为 false，避免把服务端处理慢误判为线路故障。
    public var reportsTransportFailure: Bool
    /// 复用已失效的 HTTP/1.1 Keep-Alive 连接时，`URLSession` 不会自动重试 POST 并直接抛出 `networkConnectionLost`。
    /// 开启后若请求在 5 秒内立即遇到连接断开，自动用新连接重试一次。
    public var retriesOnConnectionLost: Bool
    /// 跳过本地 URLCache，确保高频变更接口（如图片管理列表）每次都读取服务端最新结果。
    public var ignoresCache: Bool

    public init(
        _ path: String,
        method: Method = .get,
        query: [URLQueryItem] = [],
        body: Data? = nil,
        timeout: TimeInterval = HTTPClient.defaultRequestTimeout,
        reportsTransportFailure: Bool = true,
        retriesOnConnectionLost: Bool = false,
        ignoresCache: Bool = false
    ) {
        self.method = method
        self.path = path
        self.query = query
        self.body = body
        self.timeout = timeout
        self.reportsTransportFailure = reportsTransportFailure
        self.retriesOnConnectionLost = retriesOnConnectionLost
        self.ignoresCache = ignoresCache
    }

    public static func post(_ path: String, json: some Encodable & Sendable, query: [URLQueryItem] = []) throws -> APIRequest {
        APIRequest(path, method: .post, query: query, body: try JSONEncoder().encode(json))
    }
}

/// 无状态 HTTP 执行器。鉴权头由调用方传入，便于同一 client 并发服务多台服务器。
public struct HTTPClient: Sendable {
    /// 全局默认请求超时（秒），由通用设置写入，供所有未显式覆盖超时的请求读取。
    private static let defaultTimeoutLock = OSAllocatedUnfairLock<TimeInterval>(initialState: 20)

    public static var defaultRequestTimeout: TimeInterval {
        get { defaultTimeoutLock.withLock { $0 } }
        set { defaultTimeoutLock.withLock { $0 = max(5, newValue) } }
    }

    private let session: URLSession
    /// 连接层失败（超时、无法连接主机等）时回调，参数为请求的 base URL；多线路路由据此触发重新探测。
    /// 用户取消与 HTTP 状态码错误不会回调。
    private let onTransportFailure: (@Sendable (URL) -> Void)?

    public init(session: URLSession = .shared, onTransportFailure: (@Sendable (URL) -> Void)? = nil) {
        self.session = session
        self.onTransportFailure = onTransportFailure
    }

    /// 按底层 URLSession 隔离缓存作用域：生产共用 `.shared`，单测注入独立 session 时天然隔离。
    var cacheScopeID: ObjectIdentifier { ObjectIdentifier(session) }

    public func data(
        _ request: APIRequest,
        baseURL: URL,
        headers: [String: String]
    ) async throws -> (Data, HTTPURLResponse) {
        let url = try Self.makeURL(baseURL: baseURL, path: request.path, query: request.query)
        var urlRequest = URLRequest(url: url, timeoutInterval: request.timeout)
        if request.ignoresCache {
            urlRequest.cachePolicy = .reloadIgnoringLocalCacheData
        }
        urlRequest.httpMethod = request.method.rawValue
        urlRequest.setValue("application/json", forHTTPHeaderField: "Accept")
        if let body = request.body {
            urlRequest.httpBody = body
            urlRequest.setValue("application/json", forHTTPHeaderField: "Content-Type")
        } else if request.method == .post {
            // 空体 POST 显式声明 Content-Length: 0，避免部分反代或 Kestrel/Emby 等待报文体导致连接重置。
            urlRequest.setValue("0", forHTTPHeaderField: "Content-Length")
        }
        for (key, value) in headers {
            urlRequest.setValue(value, forHTTPHeaderField: key)
        }

        let (data, response) = try await perform(urlRequest, request: request, baseURL: baseURL)
        guard let http = response as? HTTPURLResponse else {
            throw APIError.http(status: -1, body: nil)
        }
        switch http.statusCode {
        case 200..<300:
            return (data, http)
        case 401:
            throw APIError.unauthorized
        default:
            Log.network.error("HTTP \(http.statusCode, privacy: .public) \(request.method.rawValue, privacy: .public) \(request.path, privacy: .public)")
            throw APIError.http(status: http.statusCode, body: String(data: data.prefix(512), encoding: .utf8))
        }
    }

    /// 执行底层请求；对开启 `retriesOnConnectionLost` 且在短时间内立即断连的请求（典型失效 Keep-Alive socket）重试一次。
    private func perform(
        _ urlRequest: URLRequest,
        request: APIRequest,
        baseURL: URL
    ) async throws -> (Data, URLResponse) {
        let maxAttempts = request.retriesOnConnectionLost ? 2 : 1
        var attempt = 0
        while true {
            attempt += 1
            let startedAt = ContinuousClock.now
            do {
                return try await session.data(for: urlRequest)
            } catch let error as URLError {
                let elapsed = ContinuousClock.now - startedAt
                if attempt < maxAttempts, error.code == .networkConnectionLost, elapsed < .seconds(5) {
                    Log.network.warning("Socket dropped on \(request.method.rawValue, privacy: .public) \(request.path, privacy: .public), retrying once")
                    continue
                }
                if request.reportsTransportFailure, Self.isConnectivityFailure(error) {
                    onTransportFailure?(baseURL)
                }
                throw APIError.transport(error)
            }
        }
    }

    public func decode<T: Decodable>(
        _ type: T.Type,
        _ request: APIRequest,
        baseURL: URL,
        headers: [String: String]
    ) async throws -> T {
        let (data, _) = try await self.data(request, baseURL: baseURL, headers: headers)
        do {
            return try JSONDecoder.server.decode(T.self, from: data)
        } catch {
            throw APIError.decoding(String(describing: error))
        }
    }

    /// 说明线路本身不可达的错误；取消、证书等问题不代表换线路能解决。
    static func isConnectivityFailure(_ error: URLError) -> Bool {
        switch error.code {
        case .timedOut, .cannotConnectToHost, .cannotFindHost, .networkConnectionLost,
             .dnsLookupFailed, .notConnectedToInternet, .resourceUnavailable:
            true
        default:
            false
        }
    }

    /// 拼接 base URL 与相对路径，保留 base 自身的路径前缀（例如反代下的 `/jellyfin`、Emby 的 `/emby`）。
    public static func makeURL(baseURL: URL, path: String, query: [URLQueryItem]) throws -> URL {
        guard var components = URLComponents(url: baseURL, resolvingAgainstBaseURL: false) else {
            throw APIError.invalidURL(baseURL.absoluteString)
        }
        let basePath = components.path.hasSuffix("/") ? String(components.path.dropLast()) : components.path
        let relative = path.hasPrefix("/") ? path : "/" + path
        components.path = basePath + relative
        components.queryItems = query.isEmpty ? nil : query
        guard let url = components.url else {
            throw APIError.invalidURL(baseURL.absoluteString + path)
        }
        return url
    }
}

extension JSONDecoder {
    /// Jellyfin / Emby 的日期带 7 位小数秒，标准 ISO8601 解析不了，这里统一按字符串宽松解析。
    static let server: JSONDecoder = {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .custom { decoder in
            let raw = try decoder.singleValueContainer().decode(String.self)
            if let date = ServerDate.parse(raw) { return date }
            throw DecodingError.dataCorrupted(.init(codingPath: decoder.codingPath, debugDescription: "日期格式无法识别：\(raw)"))
        }
        return decoder
    }()
}

enum ServerDate {
    static func parse(_ raw: String) -> Date? {
        // 截断到毫秒，兼容 .NET 的 7 位小数。
        var value = raw
        if let dot = value.firstIndex(of: ".") {
            let fractionEnd = value[dot...].firstIndex { !$0.isNumber && $0 != "." } ?? value.endIndex
            let fraction = value[value.index(after: dot)..<fractionEnd].prefix(3)
            value = String(value[..<dot]) + "." + fraction + String(value[fractionEnd...])
        }
        if !value.hasSuffix("Z") && !value.contains("+") && value.count <= 23 { value += "Z" }
        let withFraction = Date.ISO8601FormatStyle(includingFractionalSeconds: true)
        if let date = try? withFraction.parse(value) { return date }
        return try? Date.ISO8601FormatStyle().parse(value)
    }
}
