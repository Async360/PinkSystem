using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PinkSystem.Net.Http.Handlers
{
    public sealed class RepeatHttpRequestHandlerFactory : IHttpRequestHandlerFactory
    {
        private readonly IHttpRequestHandlerFactory _handlerFactory;
        private readonly int _retryAmount;
        private readonly TimeSpan _retryDelay;
        private readonly ILoggerFactory _loggerFactory;

        private sealed class RepeatHttpRequestHandler : ExtensionHttpRequestHandler
        {
            private readonly int _retryAmount;
            private readonly TimeSpan _retryDelay;
            private readonly ILogger<RepeatHttpRequestHandler> _logger;

            public RepeatHttpRequestHandler(
                IHttpRequestHandler handler,
                int retryAmount,
                TimeSpan retryDelay,
                ILogger<RepeatHttpRequestHandler> logger
            ) : base(handler)
            {
                _retryAmount = retryAmount;
                _retryDelay = retryDelay;
                _logger = logger;
            }

            public override async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
            {
                Exception? exLast = null;

                for (var i = 1; i <= _retryAmount; i++)
                {
                    try
                    {
                        return await Handler.SendAsync(request, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (IsRetryableTransportFailure(ex))
                    {
                        exLast = ex;

                        _logger.LogWarning(ex, "Error when sending request {method} {uri}. Retry {i}/{maxRetryCount} after {delay}", request.Method, request.Uri, i, _retryAmount, _retryDelay);
                    }

                    if (i < _retryAmount)
                        await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
                }

                throw new Exception("The number of attempts has been exhausted", exLast!);
            }

            private static bool IsRetryableTransportFailure(Exception ex)
            {
                foreach (var e in Enumerate(ex))
                    if (e is ProxyConnectionRefusedException or HttpConnectionRefusedException ||
                        IsRetryableTransportMessage(e.Message))
                        return true;

                return false;
            }

            private static bool IsRetryableTransportMessage(string? message)
            {
                if (string.IsNullOrWhiteSpace(message))
                    return false;

                return message.Contains("decode_error", StringComparison.OrdinalIgnoreCase) ||
                       message.Contains("Connection closed", StringComparison.OrdinalIgnoreCase) ||
                       message.Contains("SSL connection could not be established", StringComparison.OrdinalIgnoreCase) ||
                       message.Contains("unexpected EOF", StringComparison.OrdinalIgnoreCase) ||
                       message.Contains("transport stream", StringComparison.OrdinalIgnoreCase);
            }

            private static IEnumerable<Exception> Enumerate(Exception ex)
            {
                var stack = new Stack<Exception>();
                stack.Push(ex);

                while (stack.Count > 0)
                {
                    var e = stack.Pop();
                    yield return e;

                    if (e is AggregateException aggregate)
                    {
                        foreach (var inner in aggregate.InnerExceptions)
                            stack.Push(inner);
                    }
                    else if (e.InnerException != null)
                    {
                        stack.Push(e.InnerException);
                    }
                }
            }
        }

        public RepeatHttpRequestHandlerFactory(
            IHttpRequestHandlerFactory httpRequestHandlerFactory,
            int retryAmount,
            TimeSpan retryDelay,
            ILoggerFactory loggerFactory
        )
        {
            _handlerFactory = httpRequestHandlerFactory;
            _retryAmount = retryAmount;
            _retryDelay = retryDelay;
            _loggerFactory = loggerFactory;
        }

        public IHttpRequestHandler Create(IHttpRequestHandlerOptions? options)
        {
            return new RepeatHttpRequestHandler(
                _handlerFactory.Create(options),
                _retryAmount,
                _retryDelay,
                _loggerFactory.CreateLogger<RepeatHttpRequestHandler>()
            );
        }
    }
}
