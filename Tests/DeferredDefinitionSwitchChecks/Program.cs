using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;

// Checks of DeferredDefinitionSwitch, which applies a setting that edits shared lists only at safe points
// (the Ranger's "Humanoid as a preferred enemy" in ClassesContext). Run with:
//   dotnet run --project Tests/DeferredDefinitionSwitchChecks
var count = 0;
void Check(bool value, string name)
{
    if (!value) { throw new Exception(name); }
    count++;
}

// Stand-ins for the feature definitions: identity matters, not the text.
var humanoid = new string("Humanoid".ToCharArray());
var beast = new string("Beast".ToCharArray());
var undead = new string("Undead".ToCharArray());

var ranger = new List<string> { beast, undead };
var elevatedHate = new List<string> { beast, undead };
var applies = 0;

void Apply(bool include)
{
    applies++;
    DeferredDefinitionSwitch.SetMembership(ranger, humanoid, include);
    DeferredDefinitionSwitch.SetMembership(elevatedHate, humanoid, include);
}

int Copies(List<string> list) => list.Count(x => ReferenceEquals(x, humanoid));

var sw = new DeferredDefinitionSwitch();
Check(sw.Applied == null, "nothing is applied before the first reconcile");

// Startup with the setting off still applies once, so the lists are normalised
Check(sw.Reconcile(false, false, Apply) && applies == 1 && sw.Applied == false, "the first reconcile always applies");
Check(Copies(ranger) == 0 && ranger.Count == 2, "off leaves no Humanoid");

// Repeated reconciles in both directions never leave duplicates
for (var i = 0; i < 10; i++)
{
    sw.Reconcile(true, false, Apply);
    Check(Copies(ranger) == 1 && Copies(elevatedHate) == 1, $"on leaves exactly one Humanoid (pass {i})");
    sw.Reconcile(false, false, Apply);
    Check(Copies(ranger) == 0 && Copies(elevatedHate) == 0, $"off leaves none (pass {i})");
}

// An unchanged value doesn't apply again
var before = applies;
Check(!sw.Reconcile(false, false, Apply) && applies == before, "an unchanged value isn't applied again");

// A list that somehow holds several copies is cleaned by the next apply
ranger.Add(humanoid);
ranger.Add(humanoid);
DeferredDefinitionSwitch.SetMembership(ranger, humanoid, true);
Check(Copies(ranger) == 1, "an apply leaves one copy even when there were several");
DeferredDefinitionSwitch.SetMembership(ranger, humanoid, false);
Check(Copies(ranger) == 0 && ranger.Count == 2, "and none when off, other entries untouched");

// While a character-building screen is open, changes stay desired; the next opening applies the latest once
before = applies;
Check(!sw.Reconcile(true, true, Apply), "a blocked reconcile doesn't apply");
Check(!sw.Reconcile(false, true, Apply), "nor does a second blocked one");
Check(!sw.Reconcile(true, true, Apply) && applies == before && sw.Applied == false && Copies(ranger) == 0,
    "the lists and the applied value stay as they were while blocked");
Check(sw.Reconcile(true, false, Apply) && applies == before + 1 && sw.Applied == true && Copies(ranger) == 1,
    "the next unblocked reconcile applies the latest desired value, once");

// Toggled back to the applied value while blocked: nothing to do afterwards
sw.Reconcile(false, true, Apply);
before = applies;
Check(!sw.Reconcile(true, false, Apply) && applies == before, "a change undone while blocked needs no apply");

// A failing apply leaves the applied value unchanged, so the next reconcile retries it
var failing = new DeferredDefinitionSwitch();
try
{
    failing.Reconcile(true, false, _ => throw new InvalidOperationException());
}
catch (InvalidOperationException)
{
}

Check(failing.Applied == null, "a failed apply doesn't count as applied");
var retried = false;
Check(failing.Reconcile(true, false, _ => retried = true) && retried && failing.Applied == true,
    "the next reconcile retries the same value");

// Listing (the pools' availability check, ClassesContext.IsInvocationAvailable): controlled entries follow the
// applied value only, other entries are always listed
var listing = new DeferredDefinitionSwitch();
Check(!listing.IsListed(true) && listing.IsListed(false), "before any apply a controlled entry isn't listed");
listing.Reconcile(false, false, _ => { });
Check(!listing.IsListed(true) && listing.IsListed(false), "applied off: controlled entry hidden, others listed");
listing.Reconcile(true, true, _ => { });
Check(!listing.IsListed(true), "a change to on waiting behind an open screen doesn't list the entry yet");
listing.Reconcile(true, false, _ => { });
Check(listing.IsListed(true) && listing.IsListed(false), "once applied on, the controlled entry is listed");
listing.Reconcile(false, true, _ => { });
Check(listing.IsListed(true), "a change to off waiting behind an open screen keeps the entry listed");
listing.Reconcile(false, false, _ => { });
Check(!listing.IsListed(true), "once applied off, it is hidden again");

Console.WriteLine($"{count} checks passed");
