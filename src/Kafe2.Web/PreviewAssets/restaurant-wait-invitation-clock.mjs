// Remaining time is bounded by the server observation, never by the device wall clock.
const utcWire = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|\+00:00)$/;
export function makeInvitationClock(serverUtc, expiresUtc, sentAt, arrivedAt) {
    if (typeof serverUtc !== 'string' || typeof expiresUtc !== 'string' ||
        !utcWire.test(serverUtc) || !utcWire.test(expiresUtc) ||
        !Number.isFinite(sentAt) || !Number.isFinite(arrivedAt) || sentAt < 0 || arrivedAt < sentAt) return null;
    const server = Date.parse(serverUtc), expires = Date.parse(expiresUtc);
    // Deduct full round-trip time so the UI cannot overstate the remaining opportunity due to transit.
    const budget = expires - server - (arrivedAt - sentAt);
    if (!Number.isFinite(budget)) return null;
    let last = arrivedAt;
    return Object.freeze({
        remainingSeconds(observedAt) {
            if (!Number.isFinite(observedAt)) return 0;
            last = Math.max(last,observedAt);
            return Math.max(0,Math.floor((budget - (last - arrivedAt))/1000));
        }
    });
}