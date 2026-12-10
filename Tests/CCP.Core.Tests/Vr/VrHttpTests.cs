using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CCP.Core.Vr;
using Xunit;

namespace CCP.Core.Tests.Vr
{
    public class VrHttpTests
    {
        [Fact]
        public void A_request_head_is_read_with_its_query_and_headers()
        {
            var r = VrHttpConnection.Parse("GET /__cut/resolve?id=52730&t=a%2Bb+c HTTP/1.1\r\nHost: x\r\nRange: bytes=0-\r\nX-A: 1\r\nx-a: 2");
            Assert.Equal("GET", r.Method);
            Assert.Equal("/__cut/resolve", r.Path);
            Assert.Equal("52730", r.QueryValue("id"));
            Assert.Equal("a+b c", r.QueryValue("t"));
            Assert.Equal("bytes=0-", r.Header("range"));
            Assert.Equal("1, 2", r.Header("X-A"));
            Assert.True(r.KeepAlive);
            Assert.False(VrHttpConnection.Parse("GET / HTTP/1.1\r\nConnection: close").KeepAlive);
            Assert.False(VrHttpConnection.Parse("GET / HTTP/1.0").KeepAlive);
        }

        [Theory]
        [InlineData("GET / HTTP/1.1\r\nContent-Length: 5", 400)]
        [InlineData("GET / HTTP/1.1\r\nTransfer-Encoding: chunked", 400)]
        [InlineData("GET x HTTP/1.1", 400)]
        [InlineData("GET / HTTP/2.0", 505)]
        [InlineData("GET /", 400)]
        [InlineData("GET / HTTP/1.1\r\nno colon here", 400)]
        public void A_body_or_a_bad_head_is_refused(string head, int status)
            => Assert.Equal(status, Assert.Throws<VrHttpError>(() => VrHttpConnection.Parse(head)).Status);

        [Fact]
        public async Task Requests_sent_together_are_read_one_by_one_and_an_oversized_head_is_refused()
        {
            var two = Encoding.ASCII.GetBytes("GET /a HTTP/1.1\r\nHost: x\r\n\r\nGET /b HTTP/1.1\r\nHost: x\r\n\r\n");
            var c = new VrHttpConnection(new MemoryStream(two));
            Assert.Equal("/a", (await c.ReadRequestAsync(CancellationToken.None))!.Path);
            Assert.Equal("/b", (await c.ReadRequestAsync(CancellationToken.None))!.Path);
            Assert.Null(await c.ReadRequestAsync(CancellationToken.None));

            var big = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nX: " + new string('a', VrHttpConnection.MaxHead) + "\r\n\r\n");
            var e = await Assert.ThrowsAsync<VrHttpError>(() => new VrHttpConnection(new MemoryStream(big)).ReadRequestAsync(CancellationToken.None));
            Assert.Equal(431, e.Status);

            var cut = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost");
            await Assert.ThrowsAsync<VrHttpError>(() => new VrHttpConnection(new MemoryStream(cut)).ReadRequestAsync(CancellationToken.None));
        }
    }
}
