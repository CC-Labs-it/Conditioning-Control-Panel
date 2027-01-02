# Mac test changes

## WebKit error control

The new failure step in the Home probe originally requested an empty response. [The test server saw the request](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53267542718/job/164960631733), but the adapter reported no failed completion before timeout. An empty response can occur only after a connection has opened. Keep a second loopback port reserved without listening, check its exact rejected request, require one named failure before the adapter reports the error and keep the original page, restart and media checks. The check records only the outcomes of these assertions.
