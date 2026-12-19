import assert from 'node:assert/strict';
import {makeInvitationClock} from '../src/Kafe2.Web/PreviewAssets/restaurant-wait-invitation-clock.mjs';

const server='2026-12-16T17:00:00.1234567+00:00';
const expiry='2026-12-16T17:00:15.123Z';
const test = (name, callback) => { callback(); console.log('PASS: '+name); };
test('uses server UTC and conservatively counts network time',()=>{
    const clock=makeInvitationClock(server,expiry,100,1100);
    assert.equal(clock.remainingSeconds(1100),14);
    assert.equal(clock.remainingSeconds(2601),12);
});
test('timer cannot increase when timestamps are out of order',()=>{
    const clock=makeInvitationClock(server,expiry,100,1100);
    assert.equal(clock.remainingSeconds(5100),10);
    assert.equal(clock.remainingSeconds(2100),10);
});
test('zero persists after runtime jumps or timer suspension',()=>{
    const clock=makeInvitationClock(server,expiry,100,1100);
    assert.equal(clock.remainingSeconds(99000),0);
    assert.equal(clock.remainingSeconds(3200),0);
});
test('already expired, in transit at expiry or subsecond never promises a usable window',()=>{
    assert.equal(makeInvitationClock(expiry,server,100,200).remainingSeconds(200),0);
    assert.equal(makeInvitationClock(server,expiry,100,16000).remainingSeconds(16000),0);
    assert.equal(makeInvitationClock(server,expiry,100,14500).remainingSeconds(14500),0);
});
test('no wall-clock fallback for broken or non-UTC samples',()=>{
    for(const [a,b,x,y] of [[null,expiry,100,200],[server,'NaN',100,200],
        [server,expiry.replace('Z','+03:30'),100,200],[server,expiry,300,200],[server,expiry,NaN,200]])
        assert.equal(makeInvitationClock(a,b,x,y),null);
    assert.equal(makeInvitationClock(server,expiry,100,200).remainingSeconds(NaN),0);
});