// Synthetic closed minute plus one minute of earlier context. No exchange or account access.
for (const symbol of ['SOLUSDT','BTCUSDT','ETHUSDT']) {
  for (const opened of [1704056340000,1704056400000]) {
    console.log(JSON.stringify({symbol,opened,closed:opened+60000,available:opened+60001,
      open:1,high:2,low:1,close:2,volume:0,source:'Bybit linear 1m'}));
  }
}
