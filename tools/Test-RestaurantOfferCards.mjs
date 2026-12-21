import assert from 'node:assert/strict';
import {makeOfferCards} from '../src/Kafe2.Web/PreviewAssets/restaurant-offer-cards.mjs';
const a='e156ac58-374e-4005-a0c9-09892aaefa22', b='28d707d7-64b1-4f2c-97c9-542c622f6a63';
const zone='Asia/Tehran';
const offer={branchId:a,offerId:b,branchName:'رستوران دریا',discountBasisPoints:1255,
    indicativeRial:1_260_004,startsUtc:'2026-12-17T19:00:00+00:00'};
const payload={state:'options',checkedAtUtc:'2026-12-16T17:00:00+00:00',offers:[offer]};
const make=(modified)=>makeOfferCards({...payload,offers:[{...offer,...modified}]},zone);
const row=make({}).cards[0];
assert.equal(row.indicativePrice,'۱۲۶٬۰۰۰ تومان و ۴ ریال');
assert.equal(row.discountLabel,'۱۲٫۵۵٪');
assert.equal(row.title,offer.branchName);
assert.equal(make({indicativeRial:7}).cards[0].indicativePrice,'۷ ریال');
console.log('PASS: prices reflect exact server rials, with Persian formatting and no lost remainder');
assert(row.capacityLabel.includes('در زمان بررسی') && row.disclaimer.includes('دوباره بررسی'));
assert.notEqual(makeOfferCards(payload,zone).checkedLabel,makeOfferCards(payload,'UTC').checkedLabel);
console.log('PASS: known capacity is conditional and freshness uses the city timezone');
for(const modified of [{indicativeRial:0},{indicativeRial:1.9},{discountBasisPoints:999},
    {branchId:'00000000-0000-0000-0000-000000000000'},{branchName:'fake\u202e'},{startsUtc:'2026-12-16T17:00:00Z'}])
    assert.equal(make(modified),null);
console.log('PASS: invalid amounts, discounts, labels, identities and outdated times fail closed');
assert.equal(makeOfferCards({...payload,offers:[offer,{...offer,offerId:b.toUpperCase()}]},zone),null);
assert.equal(makeOfferCards({...payload,checkedAtUtc:'2026-12-16T17:00:00'},zone),null);
assert.equal(makeOfferCards(payload,'Not/AZone'),null);
console.log('PASS: duplicate recommendations, ambiguous timestamp and invalid city timezone are rejected');
assert.equal(makeOfferCards({...payload,state:'nothing_verified',offers:[]},zone).cards.length,0);
assert.equal(makeOfferCards({...payload,state:'clarify'},zone),null);
console.log('PASS: no-match guidance cannot present a contradictory purchasable card');
