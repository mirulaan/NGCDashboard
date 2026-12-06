# Network Configuration

## Eth1 (10gtek)
* **IP Address:** `10.10.1.1`
* **Subnet Mask:** `255.255.255.0`

### PRE
| Speed / Type | Device Name | IP Address |
| :--- | :--- | :--- |
| gige | `PRE_TOP` | `10.10.1.21` |
| gige | `PRE_BTM` | `10.10.1.22` |
| gige | `PRE_LIC` | `10.10.1.23` |

### POST_TOP
| Speed / Type | Device Name | IP Address |
| :--- | :--- | :--- |
| gige | `POST_TOP_01` | `10.10.1.31` |
| gige | `POST_TOP_02` | `10.10.1.32` |
| gige | `POST_LIC_TOP` | `10.10.1.33` |

### POST_BTM
| Speed / Type | Device Name | IP Address |
| :--- | :--- | :--- |
| gige | `POST_BTM_01` | `10.10.1.41` |
| gige | `POST_BTM_02` | `10.10.1.42` |
| gige | `POST_LIC_BTM` | `10.10.1.43` |

### GSS
| Speed / Type | Device Name | IP Address |
| :--- | :--- | :--- |
| gige | `GSS_TOP` | `10.10.1.51` |
| gige | `GSS_BTM` | `10.10.1.52` |
| gige | `GSS_LIC` | `10.10.1.53` |

### FV
| Speed / Type | Device Name | IP Address |
| :--- | :--- | :--- |
| gige | `FV_TOP` | `10.10.1.61` |
| gige | `FV_BTM` | `10.10.1.62` |
| gige | `FV_LIC` | `10.10.1.63` |

---

## Eth4 (POE Switch)
* **IP Address:** `10.10.2.1`
* **Subnet Mask:** `255.255.255.0`

| Speed / Type | Device Name | IP Address |
| :--- | :--- | :--- |
| 100Mbps | `Thermal_01` | `10.10.2.11` |
| 100Mbps | `Thermal_02` | `10.10.2.12` |
| 100Mbps | `Thermal_03` | `10.10.2.13` |
| 100Mbps | `Thermal_04` | `10.10.2.14` |
| 100Mbps | `Thermal_05` | `10.10.2.15` |
| 100Mbps | `Thermal_06` | `10.10.2.16` |
| 100Mbps | `Thermal_07` | `10.10.2.17` |

---

## Eth4 (Secondary / Alias)
* **IP Address (Left PC):** `192.168.200.1`
* **IP Address (Right PC):** `192.168.200.2`
* **Subnet Mask:** `255.255.255.0`

| Speed / Type | Device Name | IP Address | Notes |
| :--- | :--- | :--- | :--- |
| PC | `Left_PC` | `192.168.200.1` | Ping from Right PC |
| PC | `Right_PC` | `192.168.200.2` | Ping from Left PC |
| 100Mbps | `ID_reader` | `192.168.200.10` | |

---

## Eth3
* **IP Address:** `10.10.4.1`
* **Subnet Mask:** `255.255.255.0`

| Speed / Type | Device Name | IP Address |
| :--- | :--- | :--- |
| gige | `IO_Top` | `10.10.4.10` |
| gige | `IO_Btm` | `10.10.4.20` |
| gige | `IO_LED_Array` | `10.10.4.30` |