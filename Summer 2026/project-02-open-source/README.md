# Lost acks in socket.io

What happens to a socket.io acknowledgement if the connection drops before the answer arrives?
Tested with socket.io 4.8.3. This is a study of how the library behaves, not a change to it.

| How it was sent | When the connection dropped |
|---|---|
| `emit` + callback | Never called (waited 3 seconds) |
| `timeout(1000).emit` + callback | Called with an error |
| `emitWithAck` | Rejected with an error |
| `timeout(1000).emitWithAck` | Rejected with an error |

A plain callback has nowhere to put an error, so the client drops it. Use `timeout().emitWithAck()`
when it matters that a message arrived.

Run it:

```bash
npm install socket.io socket.io-client
node ack-test.mjs
```
