if(args.Length==1&&args[0]=="--birthday-boundary")
{
    await Phase08BirthdayBoundaryProbe.Run();
    return;
}
if(args.Length==2&&args[0]=="--ceremony"&&Guid.TryParse(args[1],out var booking))
{
    await Phase08CeremonyInvoiceProbe.Run(booking);
    return;
}
if(args.Length==5&&args.All(x=>Guid.TryParse(x,out _)))
{
    await Phase08ExactRewardsProbe.Run(Guid.Parse(args[0]),Guid.Parse(args[1]),args.Skip(2).Select(Guid.Parse).ToArray());
    return;
}
if(args.Length!=0)throw new InvalidOperationException("Unexpected arguments to isolated acceptance probe.");
await Phase08ExactAdsProbe.Run();
