# Shared by the provider test stream and the protected terraform show review.
def expected:
  [
    "aws_vpc.dev", "aws_subnet.dev", "aws_security_group.dev", "aws_instance.dev",
    "aws_ebs_volume.dev_data", "aws_volume_attachment.dev_data",
    "aws_iam_role.host", "aws_iam_instance_profile.host", "aws_iam_role_policy.host",
    "aws_iam_policy.lifecycle", "aws_dynamodb_table.lifecycle",
    "aws_s3_bucket.backups", "aws_s3_bucket_policy.backups",
    "aws_s3_bucket_versioning.backups", "aws_s3_bucket_public_access_block.backups",
    "aws_s3_bucket_server_side_encryption_configuration.backups"
  ] | map(. + "[0]") + (["runtime", "migration", "bootstrap", "edge-signing", "proxy"]
    | map("aws_secretsmanager_secret.dev[" + tojson + "]"));

def pilot_matches:
  .variables.foundation.value == {
    pilot: true, instance_type: "t3.small", vpc_cidr: "10.240.8.0/24",
    ami_id: "ami-0a084a1652a5603a3"
  } and (
    (.resource_changes | map({key: .address, value: .change.after}) | from_entries) as $r |
    $r["aws_instance.dev[0]"] as $host |
    $r["aws_subnet.dev[0]"] as $subnet |
    $r["aws_security_group.dev[0]"] as $sg |
    $r["aws_ebs_volume.dev_data[0]"] as $disk |
    $r["aws_vpc.dev[0]"].cidr_block == .variables.foundation.value.vpc_cidr and
    $subnet.cidr_block == "10.240.8.0/26" and $subnet.availability_zone == "us-east-1a" and
    $subnet.map_public_ip_on_launch == false and $sg.ingress == [] and $sg.egress == [] and
    $host.instance_type == .variables.foundation.value.instance_type and
    $host.ami == .variables.foundation.value.ami_id and
    $host.iam_instance_profile == "recruiterreply-dev-isolated-host" and
    $host.associate_public_ip_address == false and $host.disable_api_termination == true and
    $host.metadata_options[0].http_tokens == "required" and
    $host.metadata_options[0].http_put_response_hop_limit == 1 and
    $host.credit_specification[0].cpu_credits == "standard" and
    $host.root_block_device[0].encrypted == true and $host.root_block_device[0].volume_size == 10 and
    $host.root_block_device[0].volume_type == "gp3" and
    $disk.encrypted == true and $disk.size == 20 and $disk.type == "gp3"
  );

def reviewed_plan:
  if $ARGS.named.mode == "remote" then
    if length == 1 and .[0].complete == true and .[0].applyable == true and
       .[0].errored == false and any(.[0].checks[]; .address.to_display == "var.foundation") and
       all(.[0].checks[]; .status == "pass" and all(.instances[]?; .status == "pass")) and
       (.[0] | pilot_matches)
    then .[0] else error("Incomplete or unexpected remote pilot") end
  elif $ARGS.named.mode == null then
    map(select(.type == "test_plan") | .test_plan) as $plans |
    if .[-1].test_summary.status == "pass" and ($plans | length) == 1
    then $plans[0] else error("Expected one successful pilot test plan") end
  else error("Unexpected review mode") end;

reviewed_plan |
if (expected | length) != 21 or (.resource_changes | map(.address) | sort) != (expected | sort)
   or any(.resource_changes[]; .mode != "managed" or .change.actions != ["create"]
     or .change.before != null or .previous_address != null or .change.importing != null)
   or any([.resource_drift, .output_changes, .deferred_changes, .action_invocations][]; length != 0)
then error("Unexpected pilot plan. Stop for review.")
elif $ARGS.named.mode == "remote" then
  "Pilot plan verified: 21 creates, no updates or deletes.",
  "- Disconnected t3.small in us-east-1a, encrypted 10 GiB root and 20 GiB data volume.",
  (expected[] | "- `\(.)`: create")
else "Pilot plan verified: \(.resource_changes | length) creates, no updates or deletes."
end
