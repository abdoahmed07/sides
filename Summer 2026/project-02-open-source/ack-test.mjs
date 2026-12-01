// What happens to an acknowledgement when the connection drops before it arrives?
// Run it: npm install socket.io socket.io-client, then: node ack-test.mjs
import { Server } from "socket.io";
import { io as connect } from "socket.io-client";

function run(name, send) {
  return new Promise((resolve) => {
    // a server that always hangs up instead of answering
    const server = new Server(0);
    server.on("connection", (s) => s.on("test", () => s.disconnect(true)));

    const port = server.httpServer.address().port;
    const client = connect(`http://localhost:${port}`, { reconnection: false });
    let done = false;
    function finish(result) {
      if (done) return;
      done = true;
      console.log(`${name}: ${result}`);
      client.close();
      server.close();
      resolve();
    }
    client.on("connect", () => send(client, finish));
    setTimeout(() => finish("never called"), 3000);
  });
}

await run("emit + callback", (c, finish) =>
  c.emit("test", {}, () => finish("called")));

await run("timeout + callback", (c, finish) =>
  c.timeout(1000).emit("test", {}, (err) => finish(err)));

await run("emitWithAck", (c, finish) =>
  c.emitWithAck("test", {}).then(finish, finish));

await run("timeout + emitWithAck", (c, finish) =>
  c.timeout(1000).emitWithAck("test", {}).then(finish, finish));
