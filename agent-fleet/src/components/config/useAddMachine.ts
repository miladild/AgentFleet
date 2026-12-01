"use client";

import { useState } from "react";
import { fetchModels, normalizeNodeAddress } from "./configApi";
import type { FetchedModel, FleetConfigNode } from "./configTypes";
import { NODE_ROLES } from "./configConstants";
import { addMachineProblem, suggestMachineName } from "./addMachineModel";
import { withRole } from "../shared/visionPresentation";

/** Connecting to a machine's address, choosing its model, and adding it to the fleet. */
export function useAddMachine(nodes: FleetConfigNode[], onAdd: (node: FleetConfigNode) => Promise<boolean>) {
  const [address, setAddress] = useState("");
  const [connecting, setConnecting] = useState(false);
  const [models, setModels] = useState<FetchedModel[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [model, setModel] = useState("");
  const [role, setRole] = useState("standard");
  const [name, setName] = useState("");
  const [wanted, setWanted] = useState("qwen2.5-coder:7b");

  const url = normalizeNodeAddress(address);

  async function connect() {
    if (!url) return;
    setConnecting(true);
    setError(null);
    setModels(null);
    const result = await fetchModels(url);
    setConnecting(false);
    if ("error" in result) {
      setError(result.error);
      return;
    }
    setModels(result.models);
    setModel(result.models[0]?.name ?? "");
    if (!name) setName(suggestMachineName(nodes));
  }

  /** After a download onto the machine: read its models again and pick the one that was downloaded. */
  async function downloaded() {
    const result = await fetchModels(url);
    if (!("error" in result)) {
      setModels(result.models);
      setModel(result.models.find((m) => m.name === wanted || m.name === `${wanted}:latest`)?.name ?? wanted);
    }
  }

  async function add() {
    const trimmed = name.trim();
    const problem = addMachineProblem({ name: trimmed, url, model, role }, nodes);
    if (problem) return setError(problem);
    const hint = NODE_ROLES.find((r) => r.value === role)?.hint ?? "";
    const ok = await onAdd(withRole({ name: trimmed, url, model, purpose: hint, tier: "standard", vision: false, fallback: false, caveman: "off", ponytail: "off" }, role));
    if (ok) {
      setAddress("");
      setModels(null);
      setModel("");
      setName("");
      setError(null);
    }
  }

  function changeAddress(value: string) {
    setAddress(value);
    setModels(null);
    setError(null);
  }

  return {
    address, url, connecting, models, error, model, setModel, role, setRole, name, setName, wanted, setWanted,
    connect, downloaded, add, changeAddress,
  };
}
